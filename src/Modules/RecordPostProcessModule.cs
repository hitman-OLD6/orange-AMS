namespace Orange.Ams.Modules;

using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Tools;

/// <summary>
/// Record 后处理模块--通用 record 后处理基础设施（优先度 280）。
/// 维护按 currentRole 路由的 CSDelegate 注册表 + 内置默认删除 handler。
/// Build 方法对 conversation section 的 record 批量处理：
/// 查 _roleHandlers[currentRole]，有则执行 role handler；无则执行 _defaultHandler（通用删除）。
/// 整个替换流程：拆分-逐record调CSDelegate-合并，用Replace+InsertAfter替换原条目。
/// </summary>
[ContextContributor(280)]
public sealed class RecordPostProcessModule : ModuleBase, IContextContributor
{
    /// <summary>CSDelegate 签名：接收原 record + 当前 RoleId，返回替换后的 ContainerEntry 列表。</summary>
    public delegate IEnumerable<ContainerEntry> PostProcessHandler(ConversationRecord record, string currentRole);

    /// <summary>
    /// 上下文注入条目可见性 handler 签名：接收注入条目 + 当前 RoleId，返回是否保留。
    /// true=保留，false=隐藏（由本模块追加 RemoveOperation 移除）。
    /// </summary>
    public delegate bool InjectionVisibilityHandler(ContextInjectionEntry entry, string currentRole);

    private readonly Dictionary<string, PostProcessHandler> _roleHandlers = new();
    private readonly Dictionary<string, InjectionVisibilityHandler> _injectionHandlers = new();
    private readonly Lock _lock = new();

    /// <summary>
    /// 默认 handler--通配屏蔽：ContextManagerRole 的 record 只有 ContextManagerRole 自己能看见。
    /// 其他所有 Role（含空 OwnerRoleId 旧档兼容）的 record 均保留，子 Agent 切换 Role 后仍可见之前上下文。
    /// </summary>
    private readonly PostProcessHandler _defaultHandler = static (ConversationRecord record, string currentRole) =>
    {
        if (record.OwnerRoleId == "ContextManagerRole" && currentRole != "ContextManagerRole")
            return Array.Empty<ContainerEntry>();

        return new[] { new SingleMessageEntry(Guid.NewGuid().ToString(), record.ToMessage()) };
    };

    /// <summary>
    /// 上下文注入条目默认可见性 handler（内置兜底）——与对话历史通用过滤一致：
    /// ContextManagerRole 的注入内容只有 ContextManagerRole 自己可见，其余全部保留。
    /// 未注册 tag 的注入条目（如 skill 窗口）走此默认。
    /// </summary>
    private readonly InjectionVisibilityHandler _defaultInjectionHandler = static (ContextInjectionEntry entry, string currentRole) =>
    {
        if (entry.Record.OwnerRoleId == "ContextManagerRole" && currentRole != "ContextManagerRole")
            return false;

        return true;
    };

    /// <summary>注册按 currentRole 路由的 handler，写入 _roleHandlers。</summary>
    public void RegisterRoleHandler(string roleId, PostProcessHandler handler)
    {
        ArgumentNullException.ThrowIfNull(roleId);
        ArgumentNullException.ThrowIfNull(handler);
        lock (_lock) _roleHandlers[roleId] = handler;
    }

    /// <summary>注销指定 role 的 handler，返回 bool。</summary>
    public bool UnregisterRoleHandler(string roleId)
    {
        lock (_lock) return _roleHandlers.Remove(roleId);
    }

    /// <summary>
    /// 注册按 tag 路由的上下文注入条目可见性 handler（如委托后端注册 "delegation-report"）。
    /// 覆盖同 tag 已有 handler。
    /// </summary>
    public void RegisterInjectionVisibilityHandler(string tag, InjectionVisibilityHandler handler)
    {
        ArgumentNullException.ThrowIfNull(tag);
        ArgumentNullException.ThrowIfNull(handler);
        lock (_lock) _injectionHandlers[tag] = handler;
    }

    /// <summary>注销指定 tag 的注入可见性 handler，返回 bool（幂等）。</summary>
    public bool UnregisterInjectionVisibilityHandler(string tag)
    {
        lock (_lock) return _injectionHandlers.Remove(tag);
    }

    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        // grill-context-section-ordering（S7）：可见性过滤覆盖双对话历史 section（conversation=最新 + conversation-long=长期）
        var injectOps = operations.Operations
            .OfType<InjectOperation>()
            .Where(op => op.Section is "conversation" or "conversation-long")
            .ToList();

        var currentRole = Owner?.Role?.RoleId ?? "";
        Dictionary<string, PostProcessHandler> handlersSnapshot;
        lock (_lock)
        {
            handlersSnapshot = new Dictionary<string, PostProcessHandler>(_roleHandlers);
        }

        // 滚动保留（HistoryRetentionCount）：先全量统计，计算应被屏蔽（不注入给 agent）的 ToolCallId 集合
        var maskedToolCallIds = HistoryRetentionPlanner.ComputeMaskedToolCallIds(
            injectOps.Select(op => op.Entry).OfType<ParseResultEntry>(),
            name => Owner?.ToolRegistry?.GetToolFromAnyProvider(name));

        foreach (var injectOp in injectOps)
        {
            if (injectOp.Entry is not ParseResultEntry parseEntry)
                continue;

            var resultEntries = new List<ContainerEntry>();

            // AssistantRecord
            if (parseEntry.AssistantRecord is { } ar)
                resultEntries.AddRange(ProcessRecord(ar, currentRole, handlersSnapshot));

            // ToolCallRecord + ToolResultRecord pairs（先 calls 再 results 保证协议顺序）
            // 被滚动保留屏蔽的调用（call + result 成对）改为固定占位替换（不删除）：
            // 占位保留原始 Id/ToolCallId/FunctionName/Status，仅替换 arguments/result 为固定常量，
            // 保证永久区 token 序列稳定（同一被屏蔽调用各轮次 content 固定，后续条目不移位）
            var toolPairs = parseEntry.GetToolRecords();
            foreach (var (call, _) in toolPairs)
            {
                if (maskedToolCallIds.Contains(call.ToolCallId))
                {
                    resultEntries.Add(CreateRetainedCallEntry(call));
                    continue;
                }
                resultEntries.AddRange(ProcessRecord(call, currentRole, handlersSnapshot));
            }
            foreach (var (_, result) in toolPairs)
            {
                if (result is { } rr)
                {
                    if (maskedToolCallIds.Contains(rr.ToolCallId))
                    {
                        resultEntries.Add(CreateRetainedResultEntry(rr));
                        continue;
                    }
                    resultEntries.AddRange(ProcessRecord(rr, currentRole, handlersSnapshot));
                }
            }

            if (resultEntries.Count == 0)
            {
                // 所有 record 被删除 -> 移除整个条目（跟随目标条目所在 section）
                operations.Add(new RemoveOperation(injectOp.Section, parseEntry.BuildId));
            }
            else
            {
                // 构建替换条目列表（1 个=替换，多个=展开）
                var replacements = CollapseResultEntries(resultEntries);

                // 第一个条目复用 parseEntry.BuildId，Replace 后定位不变
                // 后续条目用前一个条目的 BuildId 作为 InsertAfter 锚点，保持正序
                var first = CloneWithBuildId(replacements[0], parseEntry.BuildId);
                operations.Add(new ReplaceOperation(injectOp.Section, parseEntry.BuildId, first));
                // 锚点初始为 parseEntry.BuildId（first 被克隆后的 BuildId），之后取每个新插入条目自身的 BuildId
                var prevBuildId = parseEntry.BuildId;
                for (var i = 1; i < replacements.Count; i++)
                {
                    operations.Add(new InsertAfterOperation(injectOp.Section, prevBuildId, replacements[i]));
                    prevBuildId = replacements[i].BuildId;
                }
            }
        }

        // 独立扫描循环：全 section 的注入类操作中的上下文注入条目，按 tag 路由 handler 过滤
        Dictionary<string, InjectionVisibilityHandler> injectionHandlersSnapshot;
        lock (_lock)
        {
            injectionHandlersSnapshot = new Dictionary<string, InjectionVisibilityHandler>(_injectionHandlers);
        }
        ProcessInjectionEntries(operations, currentRole, injectionHandlersSnapshot);

        return operations;
    }

    /// <summary>
    /// 独立处理上下文注入条目：遍历所有 section 的 Inject/InsertAfter/InsertBefore 操作，
    /// 对 Entry is ContextInjectionEntry 按 Tag 路由 handler（空 Tag 或未注册 → 内置默认 handler）。
    /// 返回 false（隐藏）时追加 RemoveOperation 移除该条目。
    /// </summary>
    private void ProcessInjectionEntries(ContextOperationContainer operations, string currentRole,
        Dictionary<string, InjectionVisibilityHandler> handlers)
    {
        foreach (var op in operations.Operations.ToList())
        {
            ContextInjectionEntry? injectionEntry = op switch
            {
                InjectOperation inject => inject.Entry as ContextInjectionEntry,
                InsertAfterOperation insertAfter => insertAfter.Entry as ContextInjectionEntry,
                InsertBeforeOperation insertBefore => insertBefore.Entry as ContextInjectionEntry,
                _ => null,
            };
            if (injectionEntry is null)
                continue;

            bool keep = handlers.TryGetValue(injectionEntry.Tag, out var handler)
                ? handler(injectionEntry, currentRole)
                : _defaultInjectionHandler(injectionEntry, currentRole);

            if (!keep)
                operations.Add(new RemoveOperation(op.Section, injectionEntry.BuildId));
        }
    }

    /// <summary>滚动保留屏蔽的 call 占位内容（固定常量，保证前缀 token 稳定）。</summary>
    private const string RetainedCallPlaceholder = "{\"__retained__\":true}";

    /// <summary>滚动保留屏蔽的 result 占位内容（固定常量，保证前缀 token 稳定）。</summary>
    private const string RetainedResultPlaceholder = "{\"__retained__\":true}";

    /// <summary>创建滚动保留屏蔽的 call 占位条目：保留原始 Id/ToolCallId/FunctionName，仅替换 arguments 为固定占位。</summary>
    private static ContainerEntry CreateRetainedCallEntry(ToolCallRecord call)
    {
        var placeholder = call.WithContent(RetainedCallPlaceholder);
        return new SingleMessageEntry(Guid.NewGuid().ToString(), placeholder.ToMessage());
    }

    /// <summary>创建滚动保留屏蔽的 result 占位条目：保留原始 Id/ToolCallId/Status，仅替换 result 为固定占位。</summary>
    private static ContainerEntry CreateRetainedResultEntry(ToolResultRecord result)
    {
        var placeholder = result.WithContent(RetainedResultPlaceholder);
        return new SingleMessageEntry(Guid.NewGuid().ToString(), placeholder.ToMessage());
    }

    /// <summary>合并连续的 SingleMessageEntry 回 ParseResultEntry？不，保持展开状态。</summary>
    private static List<ContainerEntry> CollapseResultEntries(List<ContainerEntry> entries)
    {
        // 直接返回展开后的条目列表（单个 record 的处理结果已经是 SingleMessageEntry 或用户自定义条目）
        return entries;
    }

    /// <summary>克隆条目但替换 BuildId。</summary>
    private static ContainerEntry CloneWithBuildId(ContainerEntry entry, string buildId)
    {
        if (entry is SingleMessageEntry sme)
            return new SingleMessageEntry(buildId, sme.Message);

        // 其他条目类型用 Inject 原始条目（罕见路径）
        return entry;
    }

    /// <summary>
    /// 按 currentRole 路由 handler：查 _roleHandlers[currentRole]，有则执行 role handler；
    /// 无则执行 _defaultHandler（通用删除逻辑）。
    /// </summary>
    private IEnumerable<ContainerEntry> ProcessRecord(ConversationRecord record, string currentRole,
        Dictionary<string, PostProcessHandler> handlers)
    {
        if (handlers.TryGetValue(currentRole, out var handler))
            return handler(record, currentRole);

        return _defaultHandler(record, currentRole);
    }
}
