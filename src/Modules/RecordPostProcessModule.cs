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

    private readonly Dictionary<string, PostProcessHandler> _roleHandlers = new();
    private readonly Lock _lock = new();

    /// <summary>
    /// 默认 handler--通配屏蔽：CompressionRole 的 record 只有 CompressionRole 自己能看见。
    /// 其他所有 Role（含空 OwnerRoleId 旧档兼容）的 record 均保留，子 Agent 切换 Role 后仍可见之前上下文。
    /// </summary>
    private readonly PostProcessHandler _defaultHandler = static (ConversationRecord record, string currentRole) =>
    {
        if (record.OwnerRoleId == "CompressionRole" && currentRole != "CompressionRole")
            return Array.Empty<ContainerEntry>();

        return new[] { new SingleMessageEntry(Guid.NewGuid().ToString(), record.ToMessage()) };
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

    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        var injectOps = operations.Operations
            .OfType<InjectOperation>()
            .Where(op => op.Section == "conversation")
            .ToList();

        var currentRole = Owner?.Role?.RoleId ?? "";
        Dictionary<string, PostProcessHandler> handlersSnapshot;
        lock (_lock)
        {
            handlersSnapshot = new Dictionary<string, PostProcessHandler>(_roleHandlers);
        }

        foreach (var injectOp in injectOps)
        {
            if (injectOp.Entry is not ParseResultEntry parseEntry)
                continue;

            var resultEntries = new List<ContainerEntry>();

            // AssistantRecord
            if (parseEntry.AssistantRecord is { } ar)
                resultEntries.AddRange(ProcessRecord(ar, currentRole, handlersSnapshot));

            // ToolCallRecord + ToolResultRecord pairs（先 calls 再 results 保证协议顺序）
            var toolPairs = parseEntry.GetToolRecords();
            foreach (var (call, _) in toolPairs)
                resultEntries.AddRange(ProcessRecord(call, currentRole, handlersSnapshot));
            foreach (var (_, result) in toolPairs)
            {
                if (result is { } rr)
                    resultEntries.AddRange(ProcessRecord(rr, currentRole, handlersSnapshot));
            }

            if (resultEntries.Count == 0)
            {
                // 所有 record 被删除 -> 移除整个条目
                operations.Add(new RemoveOperation("conversation", parseEntry.BuildId));
            }
            else
            {
                // 构建替换条目列表（1 个=替换，多个=展开）
                var replacements = CollapseResultEntries(resultEntries);

                // 第一个条目复用 parseEntry.BuildId，Replace 后定位不变
                // 后续条目用前一个条目的 BuildId 作为 InsertAfter 锚点，保持正序
                var first = CloneWithBuildId(replacements[0], parseEntry.BuildId);
                operations.Add(new ReplaceOperation("conversation", parseEntry.BuildId, first));
                // 锚点初始为 parseEntry.BuildId（first 被克隆后的 BuildId），之后取每个新插入条目自身的 BuildId
                var prevBuildId = parseEntry.BuildId;
                for (var i = 1; i < replacements.Count; i++)
                {
                    operations.Add(new InsertAfterOperation("conversation", prevBuildId, replacements[i]));
                    prevBuildId = replacements[i].BuildId;
                }
            }
        }

        return operations;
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
    /// 在传递给 handler 前，对 ToolCallRecord 应用历史参数截断（Q14 裁定）。
    /// </summary>
    private IEnumerable<ContainerEntry> ProcessRecord(ConversationRecord record, string currentRole,
        Dictionary<string, PostProcessHandler> handlers)
    {
        // Q14：上下文构建时应用参数截断--ToolCallRecord 副本参数被递归截断，原始记录保留真实参数
        var effectiveRecord = ApplyArgumentTruncation(record);

        if (handlers.TryGetValue(currentRole, out var handler))
            return handler(effectiveRecord, currentRole);

        return _defaultHandler(effectiveRecord, currentRole);
    }

    /// <summary>
    /// 若记录是 ToolCallRecord 且对应 ToolFunction 标注了 TruncateArgumentsInHistory（>0），
    /// 创建参数被递归截断的副本（原始记录不变，保留真实参数供读档恢复）。
    /// </summary>
    private ConversationRecord ApplyArgumentTruncation(ConversationRecord record)
    {
        if (record is not ToolCallRecord callRecord)
            return record;

        var function = Owner?.ToolRegistry?.GetToolFromAnyProvider(callRecord.FunctionName);
        if (function?.TruncateArgumentsInHistory is { } limit && limit > 0)
            return callRecord.WithContent(ArgumentTruncator.Truncate(callRecord.ArgumentsJson, limit));

        return record;
    }
}
