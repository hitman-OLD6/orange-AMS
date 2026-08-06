using System.Text.Json;
using System.Text.RegularExpressions;

using Orange.Ams.Definitions;
using Orange.Ams.Modules;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 委托工具集——内置静态工具类，5 个 [ToolFunction] 方法。
/// 经 ToolReflectionScanner.ScanType(typeof(DelegationTools)) 注册。
/// </summary>
[ToolPackage("ams")]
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

    /// <summary>读取指定委托类型的委托 Schema。</summary>
    [ToolFunction("读取指定委托类型的委托 Schema。")]
    public static object GetDelegationSchema(
        [ToolParameter("委托类型 TypeId")] string delegationType,
        ToolCallContext context = null!)
    {
        var allowedTypes = context.Agent.Role!.AllowedDelegationTypes;
        var definition = DelegationTypeRegistry.Get(delegationType);

        // 验收者（GrillReviewerModule 持有者）AllowedDelegationTypes 为空，跳过访问检查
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

    /// <summary>发起委托，经委托后端工厂创建后端+句柄，阻塞等待子 Agent 汇报。</summary>
    [ToolFunction("发起委托，创建子 Agent 执行任务。阻塞等待子 Agent 汇报。", UseDelegationTimeout = true, RestoreStrategy = RestoreStrategy.Delegation)]
    public static async Task<ToolResult> SubmitDelegation(
        [ToolParameter("委托类型 TypeId")] string delegationType,
        [ToolParameter("按委托 Schema 填写的委托 JSON")] string delegationJson,
        [ToolParameter("是否启用 grill 对齐流程。仅对文件级或类/功能流程级复杂度的任务启用（涉及多文件协作、架构决策、公共 API 设计等），方法级/单文件局部修改不启用。默认 false")] bool useGrill = false,
        [ToolParameter("要预装到子 Agent 的 Skill ID 列表（可选）。子 Agent 生成后自动注入这些 Skill 窗口，无需自行 ReadSkill。")] string[]? skillsToUse = null,
        ToolCallContext context = null!,
        CancellationToken ct = default)
    {
        try
        {
            var allowedTypes = context.Agent.Role!.AllowedDelegationTypes;
            var definition = DelegationTypeRegistry.Get(delegationType);

            if (definition is null || !IsDelegationAccessible(delegationType, allowedTypes))
                return ToolResult.Error(context.ToolCallId, "委托类型不可访问或不存在");

            // JSON 合法性校验
            if (!TryParseJson(delegationJson))
                return ToolResult.Error(context.ToolCallId, "委托 JSON 格式非法");

            // 新路径：经 DelegationHandlerModule.CreateBackend 创建后端+获取句柄
            var (handle, _) = context.Agent.DelegationHandler!.CreateBackend(definition, delegationJson, context.LayerId, useGrill, context.ToolCallId, skillsToUse);

            // 用后端配置超时创建链接 CTS（链接父级 ct，确保父级取消传播）
            using var waitCts = CreateToolWaitCts(definition, ct, useGrill);
            var report = await handle.ReportTask.WaitAsync(waitCts.Token).ConfigureAwait(false);

            return ToolResult.Success(context.ToolCallId,
                JsonSerializer.Serialize(new
                {
                    reportType = report.ReportTypeId,
                    hasReport = true,
                }));
        }
        catch (OperationCanceledException)
        {
            return ToolResult.Timeout(context.ToolCallId, "委托超时");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>
    /// 提交委托汇报。多 agent 场景：grill Implementation 阶段成功类汇报被委托后端拦截触发验收，
    /// 其余直接经 ParentDelegationHandler 写后端模块后终止自身；内部委托场景切回原 role + 触发 ReportTcs。
    /// </summary>
    [ToolFunction("提交委托汇报。写汇报到父 Agent 后端模块后终止自身。grill 模式下成功类汇报会自动触发验收。", TimeoutSeconds = 840)]
    public static async Task<ToolResult> SubmitReport(
        [ToolParameter("汇报类型标识（对应可用汇报列表中的 type）")] string reportTypeId,
        [ToolParameter("按汇报 Schema 填写的汇报 JSON")] string reportJson,
        ToolCallContext context = null!,
        CancellationToken ct = default)
    {
        try
        {
            // 场景检测1（多 agent）：查 DelegationModule
            var delegationModule = context.Agent.GetModule<DelegationModule>();
            if (delegationModule is not null)
            {
                // JSON 合法性校验
                if (!TryParseJson(reportJson))
                    return ToolResult.Error(context.ToolCallId, "汇报 JSON 格式非法");

                // grill 模式拦截：Implementation 阶段成功类汇报 → 委托后端拦截并触发验收（阻塞等待结果）
                var grillDelegation = context.Agent.GetModule<GrillDelegationModule>();
                if (grillDelegation is not null && grillDelegation.Phase == GrillPhase.Implementation
                    && reportTypeId is not ("Failure" or "CapabilityGap" or "Impossible"))
                {
                    return await InterceptReportAsync(context, grillDelegation, reportTypeId, reportJson, ct).ConfigureAwait(false);
                }

                // 多 agent 路径：FindByChildAgentId + WriteReport + LinkedCts.Cancel
                var parentHandler = delegationModule.ParentDelegationHandler;
                DelegationBackendModule? backendModule = null;
                if (parentHandler is not null)
                    backendModule = parentHandler.FindByChildAgentId(context.Agent.Id);

                if (backendModule is null)
                    return ToolResult.Error(context.ToolCallId, "未找到对应委托后端模块");

                backendModule.WriteReport(reportTypeId, reportJson);
                delegationModule.LinkedCts.Cancel();

                var resultJson = JsonSerializer.Serialize(new { submitted = true, reportType = reportTypeId });
                return ToolResult.Success(context.ToolCallId, resultJson);
            }

            // 场景检测2（内部委托）：查 InternalDelegationContextModule
            var contextModule = context.Agent.GetModule<InternalDelegationContextModule>();
            if (contextModule is not null)
            {
                // JSON 合法性校验
                if (!TryParseJson(reportJson))
                    return ToolResult.Error(context.ToolCallId, "汇报 JSON 格式非法");

                var backendModule = contextModule.BackendModule
                    ?? throw new InvalidOperationException("内部委托上下文模块的后端模块引用为 null");

                // 写汇报
                backendModule.WriteReport(reportTypeId, reportJson);

                // 投递 RoleSwitchSignal 切回原 role
                context.Agent.AgentFlow?.PostSignal(new RoleSwitchSignal(backendModule.OriginRoleId));

                // 触发 ReportTcs（唤醒 ExecuteAsync）
                backendModule.ReportTcs.SetResult(new Report(reportTypeId, reportJson));

                // 压缩委托结束：注销 CompressionRole role handler，恢复默认可见性
                if (context.Agent.GetModule<CompressionModule>() is not null)
                {
                    context.Agent.GetModule<RecordPostProcessModule>()?.UnregisterRoleHandler("CompressionRole");
                }

                var resultJson = JsonSerializer.Serialize(new { submitted = true, reportType = reportTypeId });
                return ToolResult.Success(context.ToolCallId, resultJson);
            }

            // 两者皆无
            return ToolResult.Error(context.ToolCallId, "当前 Agent 无活跃委托，无需提交汇报");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>
    /// grill 模式汇报拦截：经委托后端（GrillBackendSystem）拦截汇报并触发验收，阻塞等待验收结果。
    /// 验收通过 → 验收者已原样确认汇报并提交，子 agent 被 Cancel 终止；
    /// 验收驳回 → 反馈作为 ToolResult 内容返回（经 ToolExecutionSystem 写入对话历史），子 agent 修改后重新提交。
    /// </summary>
    private static async Task<ToolResult> InterceptReportAsync(
        ToolCallContext context, GrillDelegationModule grillDelegation,
        string reportTypeId, string reportJson, CancellationToken ct)
    {
        var agent = context.Agent;

        // 获取或创建 GrillBackendModule（grill 委托后端）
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
                // 验收者已原样确认汇报并提交 + Cancel LinkedCts，子 agent 即将终止
                return ToolResult.Success(context.ToolCallId,
                    """{"review":"accepted","submitted":true}""");
            case InterceptionOutcome.Rejected:
                // 反馈作为 ToolResult 内容返回（经 ToolExecutionSystem 写入对话历史）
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
    /// 唤醒已归档的子 Agent——经 FindByChildArchiveId 找后端模块 + 后端 ReactivateAsync + 阻塞等待。
    /// </summary>
    /// <param name="childArchiveId">子 Agent 完整存档 ID（{agentId}#{version}）。</param>
    /// <param name="mode">唤醒模式："replace"（替换委托）/ "inject"（注入消息）。</param>
    /// <param name="content">replace 模式为 delegationJson；inject 模式为 injectionJson。</param>
    [ToolFunction("唤醒已归档的子 Agent。replace 模式用新委托内容重建；inject 模式保留原委托并追加修正消息。阻塞等待子 Agent 完成。", UseDelegationTimeout = true)]
    public static async Task<ToolResult> LoadAgentArchive(
        [ToolParameter("子 Agent 完整存档 ID")] string childArchiveId,
        [ToolParameter("唤醒模式：replace 或 inject")] string mode,
        [ToolParameter("replace 模式为委托 JSON；inject 模式为注入 JSON")] string content,
        ToolCallContext context = null!,
        CancellationToken ct = default)
    {
        try
        {
            if (mode is not "replace" and not "inject")
                return ToolResult.Error(context.ToolCallId, $"mode 必须为 'replace' 或 'inject'，实际为 '{mode}'");

            // 新路径：经 DelegationHandlerModule.FindByChildArchiveId 找后端模块
            var handler = context.Agent.DelegationHandler!;
            var backendModule = handler.FindByChildArchiveId(childArchiveId);

            if (backendModule is not null)
            {
                // 新路径：后端 ReactivateAsync
                var backendSystem = backendModule.BackendSystem
                    ?? throw new InvalidOperationException("后端 System 未创建");

                // 创建新句柄（汇报字段重置由 ReactivateAsync 内部在读档后负责--提前 reset 会清空 ChildArchiveId 导致读档失败）
                var newHandle = new DelegationHandle(Guid.NewGuid().ToString("N"),
                    onAbort: () => backendSystem.Abort(),
                    onArchive: () => backendSystem.Archive());
                backendModule.SetHandle(newHandle);
                backendModule.ToolCallId = context.ToolCallId;

                // 启动唤醒（fire-and-forget），阻塞等待结果
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await backendSystem.ReactivateAsync(newHandle, mode, content).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        if (!newHandle.ReportTask.IsCompleted)
                        {
                            var errorJson = JsonSerializer.Serialize(new { error = ex.Message });
                            backendModule.WriteReport("Failure", errorJson);
                            newHandle.SetReport(new Report("Failure", errorJson));
                        }
                    }
                });

                // 用后端配置超时创建链接 CTS（链接父级 ct）
                var def = DelegationTypeRegistry.Get(backendModule.DelegationTypeId);
                using var waitCts = CreateToolWaitCts(def, ct, useGrill: false);
                var report = await newHandle.ReportTask.WaitAsync(waitCts.Token).ConfigureAwait(false);
                return ToolResult.Success(context.ToolCallId,
                    JsonSerializer.Serialize(new { reactivated = true, mode, reportType = report.ReportTypeId }));
            }

            return ToolResult.Error(context.ToolCallId, $"未找到存档 '{childArchiveId}' 对应的后端模块");
        }
        catch (OperationCanceledException)
        {
            return ToolResult.Timeout(context.ToolCallId, "唤醒超时");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    // ═══════════════════════════════════════════
    //  参数解析失败恢复（internal，由 ToolExecutionSystem 调用）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 恢复 SubmitReport 参数解析失败--salvage reportTypeId + 构造错误汇报 + 触发委托完成。
    /// 由 ToolExecutionSystem 在参数解析失败且函数名为 SubmitReport 时调用。
    /// 逻辑与 SubmitReport 对称，区别在于 reportTypeId 从截断 JSON 中 salvage，reportJson 为错误信息。
    /// </summary>
    internal static ToolResult RecoverSubmitReportParseError(
        Agent agent, string toolCallId, string argumentsJson, Exception parseException)
    {
        // 1. 尝试从截断 JSON 中 salvage reportTypeId（通常在 JSON 开头，未被截断）
        var reportTypeId = SalvageReportTypeId(argumentsJson);

        // 2. 构造错误汇报 JSON
        var errorReportJson = JsonSerializer.Serialize(new
        {
            error = "SubmitReport 参数解析失败（可能因 reportJson 过长导致 AI 响应截断）",
            parseError = parseException.Message,
            reportTypeId,
            summary = $"参数解析失败，恢复提交汇报。salvaged reportTypeId: {reportTypeId}",
        });

        // 3. 多 agent 路径（DelegationModule 存在）
        var delegationModule = agent.GetModule<DelegationModule>();
        if (delegationModule is not null)
        {
            var parentHandler = delegationModule.ParentDelegationHandler;
            DelegationBackendModule? backendModule = null;
            if (parentHandler is not null)
                backendModule = parentHandler.FindByChildAgentId(agent.Id);

            if (backendModule is null)
                return ToolResult.Error(toolCallId, "参数解析失败且未找到对应委托后端模块");

            backendModule.WriteReport(reportTypeId, errorReportJson);
            delegationModule.LinkedCts.Cancel();

            return ToolResult.Success(toolCallId,
                JsonSerializer.Serialize(new { submitted = true, reportType = reportTypeId, recovered = true }));
        }

        // 4. 内部委托路径（InternalDelegationContextModule 存在）
        var contextModule = agent.GetModule<InternalDelegationContextModule>();
        if (contextModule is not null)
        {
            var backendModule = contextModule.BackendModule;
            if (backendModule is null)
                return ToolResult.Error(toolCallId, "参数解析失败且内部委托后端模块引用为 null");

            backendModule.WriteReport(reportTypeId, errorReportJson);
            agent.AgentFlow?.PostSignal(new RoleSwitchSignal(backendModule.OriginRoleId));
            backendModule.ReportTcs.TrySetResult(new Report(reportTypeId, errorReportJson));

            // 压缩委托结束：注销 CompressionRole role handler
            if (agent.GetModule<CompressionModule>() is not null)
            {
                agent.GetModule<RecordPostProcessModule>()?.UnregisterRoleHandler("CompressionRole");
            }

            return ToolResult.Success(toolCallId,
                JsonSerializer.Serialize(new { submitted = true, reportType = reportTypeId, recovered = true }));
        }

        // 5. 两者皆无--无法恢复
        return ToolResult.Error(toolCallId, "参数解析失败且当前 Agent 无活跃委托，无法恢复");
    }

    /// <summary>
    /// 从截断的参数 JSON 中 salvage reportTypeId。
    /// reportTypeId 通常在 JSON 开头（短字符串），截断发生在 reportJson 长字符串内部。
    /// </summary>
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

    /// <summary>JSON 合法性校验。合法返回 true，非法返回 false。</summary>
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

    /// <summary>白名单校验——委托类型是否在允许集合内。</summary>
    private static bool IsDelegationAccessible(string delegationType, IReadOnlySet<string> allowedTypes)
    {
        return allowedTypes.Contains(delegationType);
    }

    /// <summary>
    /// 创建工具 await 用链接超时 CTS——优先使用委托定义后端配置超时，回落父 ct。
    /// 确保 BackendConfig.TimeoutSeconds（如 7200s）不被 ToolCallHandle 的 DefaultDelegationTimeout 截断。
    /// </summary>
    /// <param name="def">委托定义（可 null）。</param>
    /// <param name="parentCt">父级 CancellationToken。</param>
    /// <param name="useGrill">是否启用 grill 对齐流程。true 时优先使用 GrillTimeoutSeconds，无配置则默认超时 + 600s。</param>
    private static CancellationTokenSource CreateToolWaitCts(DelegationDefinition? def, CancellationToken parentCt, bool useGrill = false)
    {
        const int defaultTimeoutSeconds = 1200; // fallback = 20 分钟

        var timeout = TimeSpan.FromSeconds(defaultTimeoutSeconds);

        // POCO 化后 BackendConfig 经 Resolver 反序列化（def.BackendConfig 已删除）
        var backendConfig = def is null ? null
            : BackendConfigResolver.Resolve(def.BackendDefinitionId, def.BackendConfigJson);

        if (useGrill)
        {
            // grill 模式：优先 GrillTimeoutSeconds → TimeoutSeconds → 默认 + 600s(10 分钟)
            if (backendConfig?.GrillTimeoutSeconds is { } grillSec)
                timeout = TimeSpan.FromSeconds(grillSec);
            else if (backendConfig?.TimeoutSeconds is { } sec)
                timeout = TimeSpan.FromSeconds(sec);
            else
                timeout = TimeSpan.FromSeconds(defaultTimeoutSeconds + 600); // 30 分钟
        }
        else
        {
            // 普通模式：优先 TimeoutSeconds → 默认
            if (backendConfig?.TimeoutSeconds is { } sec)
                timeout = TimeSpan.FromSeconds(sec);
        }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(parentCt);
        cts.CancelAfter(timeout);
        return cts;
    }
}
