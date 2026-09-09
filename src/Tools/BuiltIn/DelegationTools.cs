using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Orange.Ams.Definitions;
using Orange.Ams.Handles;
using Orange.Ams.Modules;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;
using Orange.Ams.Tools;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 委托工具集——内置静态工具类，[ToolFunction] 方法经 ToolReflectionScanner.ScanType 注册。
/// </summary>
[ToolPackage("delegation")]
public static class DelegationTools
{
    // ═══════════════════════════════════════════
    //  查询型工具（直接返回 JSON）
    // ═══════════════════════════════════════════

    /// <summary>列出当前 Role 可见的委托类型。返回 type/name/description 列表。</summary>
    [ToolFunction("列出当前 Role 可见的委托类型。返回 type/name/description 列表。")]
    public static object ListDelegation(ToolCallContext context = null!)
    {
        var allowedTypes = context.Agent.Role!.AllowedDelegationTypes;
        var definitions = DelegationTypeRegistry.GetVisible(allowedTypes);

        var delegations = definitions.Select(d => new
        {
            type = d.TypeId,
            name = d.Name,
            description = d.Description,
        }).ToArray();

        return new { delegations };
    }

    /// <summary>
    /// 列出工作区所有主 agent（活跃 + 归档）。供发起方选择主通道委托目标（三态寻址）。
    /// 活跃 = AgentRegistry 中 IsMainAgent 且未销毁；归档 = index.json MainAgents。
    /// 标题字段 S6 补充（SetAtTitle 工具 + MainAgentEntry.Title）。
    /// </summary>
    [ToolFunction("列出工作区所有主 agent（活跃 + 归档，含角色/状态）。供选择主通道委托投递目标（targetAgentId 三态寻址：活跃实例直投 / 归档实例自动激活）。")]
    public static object ListMainAgents(ToolCallContext context = null!)
    {
        var result = new List<object>();
        var activeIds = new HashSet<Guid>();

        foreach (var a in AgentRegistry.GetAll())
        {
            if (!a.IsMainAgent || a.IsDestroyed)
                continue;
            activeIds.Add(a.Id);
            result.Add(new
            {
                agentId = a.Id.ToString(),
                title = a.GetModule<AtTitleModule>()?.Title ?? "",
                role = a.Role?.RoleId ?? "",
                state = a.AgentFlow?.IsFlowIdle == true ? "Idle" : "Active",
                archived = false,
            });
        }

        if (context.Agent.Archive?.Store is { } store)
        {
            var index = store.LoadIndex();
            if (index is not null)
            {
                foreach (var e in index.MainAgents)
                {
                    if (activeIds.Contains(e.AgentId))
                        continue;
                    result.Add(new
                    {
                        agentId = e.AgentId.ToString(),
                        title = e.Title,
                        role = e.AgentType,
                        state = "Archived",
                        archived = true,
                    });
                }
            }
        }

        return new { mainAgents = result.ToArray() };
    }

    /// <summary>
    /// 给本 AT（主 agent 任务）设置简短标题，供任务列表与委托寻址展示。可重复调用覆盖（重命名）。
    /// 仅主 agent 可用（可见性经 Role 运行时扩展白名单注入，见 S1）。
    /// </summary>
    [ToolFunction("给本 AT（主 agent 任务）设置简短标题，供任务列表与委托寻址展示。可重复调用覆盖（重命名）。")]
    public static ToolResult SetAtTitle(
        [ToolParameter("标题（简短描述本任务）")] string title,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(title))
            return ToolResult.Error(context.ToolCallId, "缺少参数: title");

        if (!context.Agent.IsMainAgent)
            return ToolResult.Error(context.ToolCallId, "仅主 agent 可设置 AT 标题");

        var module = context.Agent.GetModule<AtTitleModule>();
        if (module is null)
            return ToolResult.Error(context.ToolCallId, "主 agent 无 AtTitleModule");

        module.Title = title.Trim();
        AgentRegistry.RequestTreeRefresh(); // 树根节点 / AT 栏立即反映新标题
        return ToolResult.Success(context.ToolCallId, """{"ok":true}""");
    }

    /// <summary>读取指定委托类型的委托 Schema。</summary>
    [ToolFunction("读取指定委托类型的委托 Schema。")]
    public static object GetDelegationSchema(
        [ToolParameter("委托类型 TypeId")] string delegationType,
        ToolCallContext context = null!)
    {
        var allowedTypes = context.Agent.Role!.AllowedDelegationTypes;
        var definition = DelegationTypeRegistry.Get(delegationType);

        var isReviewer = context.Agent.GetModule<GrillReviewerModule>() is not null;
        if (definition is null || (!isReviewer && !IsDelegationAccessible(delegationType, allowedTypes)))
            return ToolResult.Error(context.ToolCallId, "委托类型不可访问或不存在，请检查委托类型 ID 是否正确");

        return new
        {
            type = definition.TypeId,
            name = definition.Name,
            description = definition.Description,
            delegationSchema = SchemaNotationRenderer.Render(definition),
            backendType = definition.BackendDefinitionId,
            notationHint = "字段描述末尾的 * 表示必填字段。delegationSchema 采用中间态格式：每个字段为 [类型, 描述] 数组，enum 第三元素为值列表，array 第三元素为元素类型或子字段对象。",
        };
    }

    /// <summary>查看指定汇报类型的 Schema 和元信息。仅被委托子 Agent 可用。</summary>
    [ToolFunction("查看指定汇报类型的 Schema 和元信息。从可用汇报列表中选择一个类型查看详情。")]
    public static object GetReportSchema(
        [ToolParameter("汇报类型标识（对应可用汇报列表中的 type）")] string reportTypeId,
        ToolCallContext context = null!)
    {
        var delegationModule = context.Agent.GetModule<DelegationModule>();
        if (delegationModule is null)
            return ToolResult.Error(context.ToolCallId, "当前 Agent 无活跃委托，无法查询汇报类型");

        var def = DelegationTypeRegistry.Get(delegationModule.DelegationTypeId);
        if (def is null)
            return ToolResult.Error(context.ToolCallId, "委托类型未注册");

        var reportTypeIds = new HashSet<string>(def.ReportDefinitionIds ?? []);
        var visibleReports = ReportDefinitionRegistry.GetVisible(reportTypeIds);

        var reportDef = visibleReports.FirstOrDefault(r => r.TypeId == reportTypeId);
        if (reportDef is null)
            return ToolResult.Error(context.ToolCallId, $"汇报类型 '{reportTypeId}' 不可用，请从可用汇报列表中选择");

        return new
        {
            type = reportDef.TypeId,
            name = reportDef.Name,
            description = reportDef.Description,
            schema = SchemaNotationRenderer.Render(reportDef),
            notationHint = "字段描述末尾的 * 表示必填字段。schema 采用中间态格式：每个字段为 [类型, 描述] 数组，enum 第三元素为值列表，array 第三元素为元素类型或子字段对象。",
        };
    }

    // ═══════════════════════════════════════════
    //  创建/更新模块型工具
    // ═══════════════════════════════════════════

    /// <summary>
    /// 发起委托。无目标参数 = 创建子 Agent 执行（子通道）；指定 targetAgentId/targetRoleId = 投递给目标主 agent（主通道，主 agent 间委托）。
    /// 均同步返回"委托已发起"，汇报异步注入上下文。
    /// </summary>
    [ToolFunction("发起委托。无目标参数时创建子 Agent 执行任务；指定 targetAgentId（目标主 agent 的 AgentId，活跃或归档，归档自动激活）或 targetRoleId（新建目标 AT 的入口角色）时，投递给目标主 agent（主 agent 间委托）。同步返回已发起，汇报异步注入。", UseDelegationTimeout = true, RestoreStrategy = RestoreStrategy.Delegation)]
    public static ToolResult SubmitDelegation(
        [ToolParameter("委托类型 TypeId")] string delegationType,
        [ToolParameter("按委托 Schema 填写的委托 JSON")] string delegationJson,
        [ToolParameter("委托作用（实例级用途描述，自由字符串，可空）。仅记录进句柄元数据，对子 agent 不可见。")] string? purpose = null,
        [ToolParameter("是否启用 grill 对齐流程。仅对文件级或类/功能流程级复杂度的任务启用（涉及多文件协作、架构决策、公共 API 设计等），方法级/单文件局部修改不启用。默认 false")] bool useGrill = false,
        [ToolParameter("要预装到子 Agent 的 Skill ID 列表（可选）。子 Agent 生成后自动注入这些 Skill 窗口，无需自行 ReadSkill。")] string[]? skillsToUse = null,
        [ToolParameter("目标主 agent 的 AgentId（主通道，可选）。指定后投递给该主 agent：活跃实例直接投递，归档实例自动激活后投递。与 targetRoleId 二选一。")] string? targetAgentId = null,
        [ToolParameter("新建目标 AT 的入口角色（主通道，可选）。指定后新建一个以该入口角色为主 agent 的 AT 并投递。与 targetAgentId 二选一。")] string? targetRoleId = null,
        ToolCallContext context = null!)
    {
        try
        {
            var allowedTypes = context.Agent.Role!.AllowedDelegationTypes;
            var definition = DelegationTypeRegistry.Get(delegationType);

            if (definition is null || !IsDelegationAccessible(delegationType, allowedTypes))
                return ToolResult.Error(context.ToolCallId, "委托类型不可访问或不存在");

            if (!TryParseJson(delegationJson))
                return ToolResult.Error(context.ToolCallId, "委托 JSON 格式非法");

            // 主通道目标参数解析（三态寻址：活跃/归档实例 ID / 新建入口角色）
            Guid? targetId = null;
            if (!string.IsNullOrEmpty(targetAgentId))
            {
                if (!Guid.TryParse(targetAgentId, out var parsed))
                    return ToolResult.Error(context.ToolCallId, $"targetAgentId 格式非法: '{targetAgentId}'");
                targetId = parsed;
            }
            if (targetId is not null && !string.IsNullOrEmpty(targetRoleId))
                return ToolResult.Error(context.ToolCallId, "targetAgentId 与 targetRoleId 不能同时指定");

            // 经委托门户生成句柄（句柄负责委托后端服务，含委托作用登记），fire-and-forget 启动
            var handle = context.Agent.DelegationHandler!.SubmitDelegation(
                definition, delegationJson, context.LayerId, purpose, useGrill, context.ToolCallId, skillsToUse,
                targetId, string.IsNullOrEmpty(targetRoleId) ? null : targetRoleId);

            // 登记活跃 agent 句柄（WaitHandlesStep 主/子分流等待；主 agent 空闲态 WhenAny 唤醒）
            context.Agent.AgentFlow!.RegisterActiveAgentHandle(handle);

            // 同步返回"委托已发起"，不再 await ReportTask、不重写汇报；汇报经 DelegationHandlerModule.Build 注入下一轮上下文
            return ToolResult.Success(context.ToolCallId,
                JsonSerializer.Serialize(new
                {
                    started = true,
                    delegationId = handle.DelegationId,
                }));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>
    /// 提交委托汇报。写自己的 DelegationModule 汇报数据 + LinkedCts.Cancel 终止自己（Q9/Q10 裁定 a）。
    /// grill 模式下成功类汇报被拦截触发验收；内部委托场景切回原 role + 触发 ReportTcs。
    /// </summary>
    [ToolFunction("提交委托汇报。写汇报到自己的 DelegationModule。执行者（子 agent）汇报后终止自身；管理者（主 agent 身份）汇报后回空闲态继续服务。grill 模式下成功类汇报会自动触发验收。", TimeoutSeconds = 840)]
    public static async Task<ToolResult> SubmitReport(
        [ToolParameter("汇报类型标识（对应可用汇报列表中的 type）")] string reportTypeId,
        [ToolParameter("按汇报 Schema 填写的汇报 JSON")] string reportJson,
        [ToolParameter("汇报归属的委托 ID（持多个委托时必填；单委托可省略）")] string? delegationId = null,
        ToolCallContext context = null!,
        CancellationToken ct = default)
    {
        try
        {
            // 场景检测1（内部委托）：查 InternalDelegationContextModule
            // 内部委托是同 agent 内的"更内层"委托，必须优先于外层子 agent 委托检测。
            // 否则子 agent（持 DelegationModule）发起内部委托（如上下文维护）后，SubmitReport
            // 命中多 agent 分支，误向主 agent 提交最终汇报 + 终止自己，不切回原 role（R 修复）。
            var contextModule = context.Agent.GetModule<InternalDelegationContextModule>();
            if (contextModule is not null)
            {
                if (!TryParseJson(reportJson))
                    return ToolResult.Error(context.ToolCallId, "汇报 JSON 格式非法");

                var backendModule = contextModule.BackendModule
                    ?? throw new InvalidOperationException("内部委托上下文模块的后端模块引用为 null");

                backendModule.WriteReport(reportTypeId, reportJson);

                context.Agent.Role!.RoleSwitchSystem!.SwitchRole(backendModule.OriginRoleId);

                backendModule.ReportTcs.SetResult(new Report(reportTypeId, reportJson));

                if (context.Agent.GetModule<CompressionModule>() is not null)
                {
                    context.Agent.GetModule<RecordPostProcessModule>()?.UnregisterRoleHandler("ContextManagerRole");
                }

                var resultJson = JsonSerializer.Serialize(new { submitted = true, reportType = reportTypeId });
                return ToolResult.Success(context.ToolCallId, resultJson);
            }

            // 场景检测2（多 agent）：查 DelegationModule
            var delegationModule = context.Agent.GetModule<DelegationModule>();
            if (delegationModule is not null)
            {
                if (!TryParseJson(reportJson))
                    return ToolResult.Error(context.ToolCallId, "汇报 JSON 格式非法");

                // grill 模式拦截：Implementation 阶段成功类汇报 → 委托后端拦截并触发验收（阻塞等待结果）
                var grillDelegation = context.Agent.GetModule<GrillDelegationModule>();
                if (grillDelegation is not null && grillDelegation.Phase == GrillPhase.Implementation
                    && reportTypeId is not ("Failure" or "CapabilityGap" or "Impossible"))
                {
                    return await InterceptReportAsync(context, grillDelegation, reportTypeId, reportJson, ct).ConfigureAwait(false);
                }

                // 主 agent 间委托 grill 异步验收（S5，2026-08-24）：主 agent + MainAgentGrillModule + 该委托是 grill 委托（槽 UseGrill）
                var mainGrill = context.Agent.GetModule<MainAgentGrillModule>();
                if (mainGrill is not null)
                {
                    // 多委托场景 delegationId 必填（与 WriteReport 的 ResolveSlot 语义一致，避免静默回落槽 0）
                    if (delegationId is null && delegationModule.SlotCount > 1)
                        return ToolResult.Error(context.ToolCallId, "多委托场景必须指定归属委托 delegationId");
                    var mainSlot = delegationModule.FindSlot(delegationId ?? delegationModule.DelegationId);
                    if (mainSlot is not null && mainSlot.UseGrill
                        && reportTypeId is not ("Failure" or "CapabilityGap" or "Impossible"))
                    {
                        var slotDelegationId = delegationId ?? mainSlot.DelegationId;
                        // 未对齐槽：拒绝成功汇报，要求先完成对齐（防止绕过 grill 对齐阶段直接进验收）
                        if (mainSlot.RequirementDocPath is null)
                            return ToolResult.Error(context.ToolCallId,
                                "此委托尚未完成 grill 对齐（需求文档未产出）。请先用 AskQuestion 向临时父提问、CompleteAlignment 完成对齐后再提交汇报。");
                        // 验收中：拒绝重复提交（防止重复克隆验收对 + 轮次被无谓消耗）
                        if (mainGrill.IsReviewing(slotDelegationId))
                            return ToolResult.Error(context.ToolCallId, "此委托正在验收中，请等待验收结果。");
                        // 其他委托在验收中：串行化验收（模块级 Pending/验收对为单例，多槽并发提交会互相覆盖，review 第二轮严重 #1 修复）
                        if (mainGrill.IsReviewingAny())
                            return ToolResult.Error(context.ToolCallId, "已有其他委托正在验收中，请等待该验收完成后再提交本委托的汇报。");
                        mainGrill.InterceptReportAsync(mainSlot.ParentAgentId, slotDelegationId, reportTypeId, reportJson);
                        return ToolResult.Success(context.ToolCallId,
                            """{"review":"pending","submitted":true}""");
                    }
                }

                // 多 agent 路径：写自己的 DelegationModule（多委托时指定 delegationId 归属槽）
                // D8 分流：执行者（IsMainAgent=false）写汇报后 LinkedCts.Cancel 终止自己；
                // 主 agent（IsMainAgent=true）写汇报后不 Cancel——回 WaitInput 空闲态继续服务其余委托（R7，推广管理者行为）。
                delegationModule.WriteReport(reportTypeId, reportJson, delegationId);
                if (!context.Agent.IsMainAgent)
                {
                    delegationModule.LinkedCts.Cancel();
                }
                else
                {
                    // 主 agent 间委托汇报路由（I8，2026-08-24）：写槽后经路由器写发起方元数据 + 唤醒发起方（非 grill 槽直接路由；grill 槽走拦截分支）
                    var slot = delegationModule.FindSlot(delegationId ?? delegationModule.DelegationId);
                    if (slot is not null && slot.ParentAgentId != Guid.Empty)
                    {
                        MainAgentReportRouter.Deliver(
                            slot.ParentAgentId, slot.DelegationId, reportTypeId, reportJson, context.Agent.Role?.RoleId);
                    }
                }

                var resultJson = JsonSerializer.Serialize(new { submitted = true, reportType = reportTypeId });
                return ToolResult.Success(context.ToolCallId, resultJson);
            }

            return ToolResult.Error(context.ToolCallId, "当前 Agent 无活跃委托，无需提交汇报");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>
    /// grill 模式汇报拦截：经委托后端（GrillBackendSystem）拦截汇报并触发验收，阻塞等待验收结果。
    /// </summary>
    private static async Task<ToolResult> InterceptReportAsync(
        ToolCallContext context, GrillDelegationModule grillDelegation,
        string reportTypeId, string reportJson, CancellationToken ct)
    {
        var agent = context.Agent;

        var grillBackend = agent.GetModules<GrillBackendModule>().FirstOrDefault();
        GrillBackendSystem? backendSystem;
        if (grillBackend is null)
        {
            grillBackend = new GrillBackendModule(
                Guid.NewGuid().ToString("N"), "GrillBackend");
            agent.RegisterBackendModule(grillBackend);
            backendSystem = grillBackend.GetSystem<GrillBackendSystem>()
                ?? throw new InvalidOperationException("GrillBackendSystem 未创建");
        }
        else
        {
            backendSystem = grillBackend.GetSystem<GrillBackendSystem>();
        }

        if (backendSystem is null)
            return ToolResult.Error(context.ToolCallId, "GrillBackendSystem 不可用");

        var result = await backendSystem.TryInterceptReportAsync(
            agent, grillDelegation, reportTypeId, reportJson, ct).ConfigureAwait(false);

        switch (result.Outcome)
        {
            case InterceptionOutcome.Accepted:
                return ToolResult.Success(context.ToolCallId,
                    """{"review":"accepted","submitted":true}""");
            case InterceptionOutcome.Rejected:
                return ToolResult.Success(context.ToolCallId,
                    $$"""{"review":"rejected","submitted":false,"feedback":{{JsonSerializer.Serialize(result.Feedback ?? "")}}}""");
            case InterceptionOutcome.RoundLimitReached:
                return ToolResult.Success(context.ToolCallId,
                    $$"""{"forced_failure":true,"reason":"review_round_limit","max_rounds":{{GrillDelegationModule.MaxReviewRounds}}}""");
            case InterceptionOutcome.TimedOut:
                return ToolResult.Error(context.ToolCallId,
                    "SubmitReport 超时：验收者未在时限内调用 AcceptAndReport 或 RejectWithFeedback。验收者已销毁，请重新提交汇报。");
            default:
                return ToolResult.Error(context.ToolCallId,
                    $"汇报拦截失败：{result.Feedback ?? "未知错误"}");
        }
    }

    /// <summary>
    /// 唤醒已归档的子 Agent——经归档管理器定位句柄元数据 + 重建服务 + 服务 ReactivateAsync + 异步汇报。
    /// （读档模型退化 2026-08-21：外来克隆 sourceMainAgentId 已移除，仅保留本 AT 直属唤醒。）
    /// （读档重审 2026-08-22：去阻塞——对齐 SubmitDelegation，同步返回已唤醒，汇报经 OnChildReport 异步注入。）
    /// </summary>
    [ToolFunction("唤醒已归档的子 Agent。replace 模式用新委托内容重建；inject 模式保留原委托并追加修正消息。同步返回已唤醒，汇报异步注入上下文。", UseDelegationTimeout = true)]
    public static ToolResult LoadAgentArchive(
        [ToolParameter("子 Agent 完整存档 ID")] string childArchiveId,
        [ToolParameter("唤醒模式：replace 或 inject")] string mode,
        [ToolParameter("replace 模式为委托 JSON；inject 模式为注入 JSON")] string content,
        ToolCallContext context = null!)
    {
        try
        {
            if (mode is not "replace" and not "inject")
                return ToolResult.Error(context.ToolCallId, $"mode 必须为 'replace' 或 'inject'，实际为 '{mode}'");

            // 经归档管理器定位句柄元数据（不再经 FindByChildArchiveId 找后端模块）
            var archiveManager = context.Agent.AgentTask?.ArchiveManager;
            var meta = archiveManager?.AllMetadata().FirstOrDefault(m => m.ChildArchiveId == childArchiveId);
            if (meta is null)
                return ToolResult.Error(context.ToolCallId, $"未找到存档 '{childArchiveId}' 对应的句柄元数据");

            var def = DelegationTypeRegistry.Get(meta.DelegationTypeId ?? "");
            if (def is null)
                return ToolResult.Error(context.ToolCallId, "句柄元数据中的委托类型未注册");

            // 重建委托后端服务（服务不跨委托存续，唤醒时新建实例）
            var backendDef = BackendDefinitionRegistry.Get(def.BackendDefinitionId);
            var backendConfig = BackendConfigResolver.Resolve(def.BackendDefinitionId, def.BackendConfigJson);
            var request = new DelegationRequest
            {
                DelegationJson = "",
                ToolCallId = context.ToolCallId,
            };
            var service = backendDef?.CreateDelegationService(context.Agent, meta.HandleId, def.TypeId, backendConfig, request);
            if (service is null)
                return ToolResult.Error(context.ToolCallId, $"委托类型 '{def.TypeId}' 的后端不支持唤醒");

            if (service is SubAgentDelegationService subService)
                subService.ChildAgentId = meta.TargetAgentId ?? Guid.Empty;

            var newHandle = context.Agent.AgentTask!.CreateAgentHandle(
                context.Agent.MainHandle!, meta.HandleId, service);
            service.SetHandle(newHandle);

            _ = Task.Run(async () =>
            {
                try
                {
                    await service.ReactivateAsync(newHandle, mode, content).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    if (!newHandle.ReportTask.IsCompleted)
                        newHandle.SetException(ex);
                }
            });

            // 读档重审 2026-08-22：登记活跃 agent 句柄（对齐 SubmitDelegation）——
            // 主 agent 空闲态经 OnChildReport 推模式感知汇报，子 agent WaitHandlesStep 阻塞等待。
            context.Agent.AgentFlow!.RegisterActiveAgentHandle(newHandle);

            // 同步返回"已唤醒"确认，不再 await ReportTask；汇报经 DelegationHandlerModule.Build 异步注入。
            return ToolResult.Success(context.ToolCallId,
                JsonSerializer.Serialize(new { reactivated = true, mode, delegationId = newHandle.DelegationId }));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>判断指定 agent 是否启用 grill 模式（向上搜索 agent 树的 TaskConfigModule.EnableGrillMode）。</summary>
    private static bool IsGrillModeEnabled(Agent agent)
    {
        var current = agent;
        while (current is not null)
        {
            var tcm = current.GetModule<TaskConfigModule>();
            if (tcm is not null && tcm.EnableGrillMode)
                return true;
            var dm = current.GetModule<DelegationModule>();
            if (dm is null) break;
            current = AgentRegistry.Get(dm.ParentAgentId);
        }
        return false;
    }

    // ═══════════════════════════════════════════
    //  参数解析失败恢复（internal，由 ToolExecutionSystem 调用）
    // ═══════════════════════════════════════════

    /// <summary>恢复 SubmitReport 参数解析失败——salvage reportTypeId + 构造错误汇报 + 触发委托完成。</summary>
    internal static ToolResult RecoverSubmitReportParseError(
        Agent agent, string toolCallId, string argumentsJson, Exception parseException)
    {
        var reportTypeId = SalvageReportTypeId(argumentsJson);

        var errorReportJson = JsonSerializer.Serialize(new
        {
            error = "SubmitReport 参数解析失败（可能因 reportJson 过长导致 AI 响应截断）",
            parseError = parseException.Message,
            reportTypeId,
            summary = $"参数解析失败，恢复提交汇报。salvaged reportTypeId: {reportTypeId}",
        });

        // 内部委托路径（InternalDelegationContextModule 存在）——优先于多 agent 路径
        // （子 agent 持 DelegationModule 发起内部委托时，必须先切回原 role 再处理外层汇报，R 修复）
        var contextModule = agent.GetModule<InternalDelegationContextModule>();
        if (contextModule is not null)
        {
            var backendModule = contextModule.BackendModule;
            if (backendModule is null)
                return ToolResult.Error(toolCallId, "参数解析失败且内部委托后端模块引用为 null");

            backendModule.WriteReport(reportTypeId, errorReportJson);
            agent.Role!.RoleSwitchSystem!.SwitchRole(backendModule.OriginRoleId);
            backendModule.ReportTcs.TrySetResult(new Report(reportTypeId, errorReportJson));

            if (agent.GetModule<CompressionModule>() is not null)
            {
                agent.GetModule<RecordPostProcessModule>()?.UnregisterRoleHandler("ContextManagerRole");
            }

            return ToolResult.Success(toolCallId,
                JsonSerializer.Serialize(new { submitted = true, reportType = reportTypeId, recovered = true }));
        }

        // 多 agent 路径（DelegationModule 存在）
        var delegationModule = agent.GetModule<DelegationModule>();
        if (delegationModule is not null)
        {
            if (!agent.IsMainAgent)
            {
                // 子 agent：写槽 + 终止（与正常 SubmitReport 一致）
                delegationModule.WriteReport(reportTypeId, errorReportJson);
                delegationModule.LinkedCts.Cancel();
            }
            else
            {
                // 主 agent：不终止；路由到发起方（L3 修复——恢复路径此前不路由、多槽会抛）。
                // 参数解析失败无法 salvage delegationId，路由到第一个未完成槽。
                var slot = delegationModule.GetSlots().FirstOrDefault(s => !s.HasReport);
                if (slot is not null)
                {
                    delegationModule.WriteReport(reportTypeId, errorReportJson, slot.DelegationId);
                    if (slot.ParentAgentId != Guid.Empty)
                        MainAgentReportRouter.Deliver(slot.ParentAgentId, slot.DelegationId, reportTypeId, errorReportJson, agent.Role?.RoleId);
                }
            }

            return ToolResult.Success(toolCallId,
                JsonSerializer.Serialize(new { submitted = true, reportType = reportTypeId, recovered = true }));
        }

        return ToolResult.Error(toolCallId, "参数解析失败且当前 Agent 无活跃委托，无法恢复");
    }

    /// <summary>从截断的参数 JSON 中 salvage reportTypeId。</summary>
    private static string SalvageReportTypeId(string argumentsJson)
    {
        try
        {
            var match = Regex.Match(argumentsJson, @"""reportTypeId""\s*:\s*""([^""]*)""");
            if (match.Success && match.Groups[1].Value is { Length: > 0 } typeId)
                return typeId;
        }
        catch { }
        return "Failure";
    }

    // ═══════════════════════════════════════════
    //  Schema 校验辅助（private static）
    // ═══════════════════════════════════════════

    private static bool TryParseJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsDelegationAccessible(string delegationType, IReadOnlySet<string> allowedTypes)
    {
        return allowedTypes.Contains(delegationType);
    }
}
