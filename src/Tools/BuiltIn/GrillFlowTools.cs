using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Handles;
using Orange.Ams.Tools;
using System.IO;

namespace Orange.Ams;

/// <summary>
/// Grill 流程工具集。
/// 子 agent 工具（GrillDelegationModule 贡献可见性）：AskQuestion / SwitchToImplementation。
/// 验收触发：grill Implementation 阶段成功类汇报由 SubmitReport 拦截（GrillBackendSystem.TryInterceptReportAsync）自动触发，无显式请求工具。
/// 临时父工具（GrillAnswererModule 贡献可见性）：AnswerComplete。
/// 验收者工具（GrillReviewerModule 贡献可见性）：AcceptAndReport / RejectWithFeedback。
/// CONTEXT 包装工具（Role 白名单控制可见性）：WriteContext / WriteContextMap / AppendContext / AppendContextMap / ReplaceInContext / ReplaceInContextMap。
/// 文档编辑已移除--agent 使用标准文件工具（WriteFile/ReplaceInFile/OpenFileWindow）操作需求文档。
/// </summary>
[ToolPackage("grill")]
public static class GrillFlowTools
{
    // ═══════════════════════════════════════════
    //  子 agent 工具（GrillDelegationModule 贡献可见性）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 向临时父提问并阻塞等待回答。
    /// 经 GrillBackendSystem 创建/复用临时父，投递提问，await AnswerComplete 信号。
    /// </summary>
    [ToolFunction("向临时父（GrillAnswererRole）提问并阻塞等待回答。多轮复用同一临时父。", TimeoutSeconds = 840)]
    public static async Task<ToolResult> AskQuestion(
        [ToolParameter("提问内容（具体、引用委托字段或代码位置） 注意：解答方只能看见本参数里的内容")] string question,
        [ToolParameter("归属委托 ID（主 agent 持多个 grill 委托时指定对齐哪个槽，可空；单委托可省略）")] string? delegationId = null,
        ToolCallContext context = null!,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(question))
            return ToolResult.Error(context.ToolCallId, "缺少参数: question");

        var agent = context.Agent;

        // 主 agent 间委托 grill 对齐分支（B 本体提问，Q6a=i，2026-08-24）：
        // 主 agent 持未对齐 grill 槽（UseGrill 且 RequirementDocPath 空）时走 MainAgentGrillModule 信号机制。
        if (agent.IsMainAgent && agent.GetModule<MainAgentGrillModule>() is { } mainGrill)
        {
            var dm = agent.GetModule<DelegationModule>();
            var pendingGrill = dm?.GetSlots().Any(s => !s.HasReport && s.UseGrill && s.RequirementDocPath is null) == true;
            if (pendingGrill)
                return await mainGrill.AskQuestionAsync(question, delegationId, context.ToolCallId, ct).ConfigureAwait(false);
        }

        // 主 agent 间委托 grill 验收分支（验收方 A'' 质询受审汇报者 B'，2026-08-24）：
        // 验收方持 ReviewerContextModule，经其定位目标主 agent 的 MainAgentGrillModule。
        if (agent.GetModule<ReviewerContextModule>() is { } reviewerContext)
        {
            var target = AgentRegistry.Get(reviewerContext.TargetMainAgentId);
            if (target is null || target.IsDestroyed)
                return ToolResult.Error(context.ToolCallId, "目标主 agent 不存在或已销毁，无法质询");
            var grill = target.GetModule<MainAgentGrillModule>();
            if (grill is null)
                return ToolResult.Error(context.ToolCallId, "目标主 agent 缺少 MainAgentGrillModule，无法质询");
            return await grill.AskDefenderQuestionAsync(question, agent.Id, context.ToolCallId, ct).ConfigureAwait(false);
        }

        var grillDelegation = agent.GetModule<GrillDelegationModule>();
        if (grillDelegation is null)
            return ToolResult.Error(context.ToolCallId, "GrillDelegationModule 未注册--非 grill 模式？");

        if (grillDelegation.Phase != GrillPhase.Alignment)
            return ToolResult.Error(context.ToolCallId, "当前不在对齐阶段，无法提问");

        // 轮次门控：递增计数器，超过上限自动切换到实现阶段
        grillDelegation.GrillRoundCount++;
        if (grillDelegation.GrillRoundCount > GrillDelegationModule.MaxGrillRounds)
        {
            // 强制切换到实现阶段（跳过需求文档非空检查--硬限制优先）
            agent.Role!.SwitchRole(grillDelegation.BoundRoleId);
            // 树快照 role 显示名陈旧修复：SwitchRole 后 _activeRoots 持久节点未重建，
            // DisplayName 仍为旧 RoleId（GrillAlignerRole）。触发树刷新修正（同 ArchiveSystem 唤醒路径）。
            AgentRegistry.RequestTreeRefresh();
            grillDelegation.Phase = GrillPhase.Implementation;

            // 销毁临时父（若存在）
            var existingBackend = agent.GetModules<GrillBackendModule>().FirstOrDefault();
            existingBackend?.GetSystem<GrillBackendSystem>()?.DestroyTempParent();

            return ToolResult.Success(context.ToolCallId,
                $$"""{"forced_switch":true,"reason":"grill_round_limit","max_rounds":{{GrillDelegationModule.MaxGrillRounds}}}""");
        }

        // 获取或创建 GrillBackendModule
        var grillBackend = agent.GetModules<GrillBackendModule>().FirstOrDefault();
        GrillBackendSystem? backendSystem = null;

        if (grillBackend is null)
        {
            // 首次：创建 GrillBackendModule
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

        // 确保临时父存在（V2：单临时父跨多轮）
        backendSystem.EnsureTempParent(agent, grillDelegation);

        var tempParent = grillBackend.TempParentAgent
            ?? throw new InvalidOperationException("临时父创建失败");

        // 创建配对信号
        var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        grillBackend.CurrentAnswerSignal = signal;

        // 注入信号到临时父的 GrillAnswererModule
        var answerer = tempParent.GetModule<GrillAnswererModule>();
        if (answerer is null)
            return ToolResult.Error(context.ToolCallId, "临时父无 GrillAnswererModule");

        answerer.AnswerSignal = signal;
        answerer.ChildAgentId = agent.Id.ToString();

        // 向临时父投递提问（QI21=a：经系统注入门户 SubmitSystemInput——忙碌时暂存不丢，回 WaitInputStep 冲洗）
        tempParent.AgentFlow!.SubmitSystemInput(question);

        // await 配对信号（内部 12 分钟超时，独立于 ToolExecutionSystem 的超时）
        // 内部超时 < ToolExecutionSystem 超时（840s），确保内部先触发，留出清理时间
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(12));
        using var reg = timeoutCts.Token.Register(() => signal.TrySetCanceled());
        try
        {
            await signal.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 超时善后：清理信号 + 销毁临时父（try-catch 确保始终返回结果）
            try
            {
                grillBackend.CurrentAnswerSignal = null;
                answerer.AnswerSignal = null;
                backendSystem.DestroyTempParent();
            }
            catch
            {
                // 清理异常不阻塞返回
            }
            return ToolResult.Error(context.ToolCallId,
                "AskQuestion 超时：临时父未在时限内调用 AnswerComplete。临时父已销毁，请重新提问。");
        }

        return ToolResult.Success(context.ToolCallId,
            """{"answered":true}""");
    }

    /// <summary>
    /// 客观守门：需求文档非空 + 无 pending 提问 -> 切 Role 进入实现阶段。
    /// </summary>
    [ToolFunction("客观守门：检查需求文档非空 -> 切 Role 进入实现阶段。条件不满足返回错误。")]
    public static ToolResult SwitchToImplementation(ToolCallContext context = null!)
    {
        var agent = context.Agent;

        var grillDelegation = agent.GetModule<GrillDelegationModule>();
        if (grillDelegation is null)
            return ToolResult.Error(context.ToolCallId, "GrillDelegationModule 未注册--非 grill 模式？");

        if (grillDelegation.Phase != GrillPhase.Alignment)
            return ToolResult.Error(context.ToolCallId, "当前不在对齐阶段");

        var docManager = agent.GetModule<DocManagerModule>();
        if (docManager is null)
            return ToolResult.Error(context.ToolCallId, "DocManagerModule 未注册--grill 模式未启用？");

        // 条件：需求文档非空
        if (!docManager.IsDocumentNonEmpty(agent.Id.ToString()))
            return ToolResult.Error(context.ToolCallId,
                "无法切换到实现阶段：需求文档为空。请先完成对齐，确保临时父已写入需求文档（实现文档）。");

        // 条件满足 -> 更新 Phase -> 切 Role
        // 先更新 Phase 确保 GetVisibleTools 切换后立即返回 Implementation 阶段工具
        grillDelegation.Phase = GrillPhase.Implementation;
        agent.Role!.SwitchRole(grillDelegation.BoundRoleId);
        // 树快照 role 显示名陈旧修复：SwitchRole 后 _activeRoots 持久节点未重建，
        // DisplayName 仍为旧 RoleId（GrillAlignerRole）。触发树刷新修正（同 ArchiveSystem 唤醒路径）。
        AgentRegistry.RequestTreeRefresh();

        // 销毁临时父（R1：进入实现阶段即销毁，与后续指令注入/对话清空解耦——
        // 切 Role 后立即销毁，保证即使后续步骤异常临时父也已释放、树中节点消失）。
        // 销毁触发 Unregister → RebuildActiveTree（含新 Role 名），上方 RequestTreeRefresh 幂等冗余保留。
        var grillBackend = agent.GetModules<GrillBackendModule>().FirstOrDefault();
        grillBackend?.GetSystem<GrillBackendSystem>()?.DestroyTempParent();

        // 启用指令模块（对齐阶段为 None，实现阶段需要完整指令）
        agent.GetModule<InstructionModule>()!.InjectionMode = InjectionMode.Full;

        // 清除 grill 对齐过程的所有对话记录
        // 下一轮上下文构建只保留：委托（goal section from DelegationModule）+
        // CONTEXT + 文档位置提示（doc-location from DocManagerModule）
        agent.Conversation?.ClearEntries();

        // 注入实现阶段启动消息：ClearEntries 清空对话后，若无任何条目驱动，
        // 子 Agent 在下一轮上下文构建时只有 goal + requirement doc，LLM 可能产出纯文本
        // 导致 MaxIdleRetries 耗尽 → FlowIdle → MonitorChildIdleAsync 取消 → 委托立即失败。
        agent.Conversation?.AddEntry(new UserInputEntry(
            Guid.NewGuid().ToString("N"),
            new UserRecord(Guid.NewGuid().ToString("N"),
                "对齐阶段已完成。现在进入实现阶段，请根据需求文档开始执行委托任务。\n" +
                "完成后直接调用 SubmitReport 提交汇报，系统会自动创建验收者审查你的汇报和产物。\n" +
                "如果任务无法完成（失败/能力不足/不可行），调用 SubmitReport 提交 Failure/CapabilityGap/Impossible 失败汇报（直接提交不验收）。",
                DateTime.UtcNow)));

        return ToolResult.Success(context.ToolCallId,
            $$"""{"phase":"implementation","role_id":"{{grillDelegation.BoundRoleId}}"}""");
    }

    /// <summary>
    /// 主 agent 间委托 grill 对齐完成——客观守门（需求文档非空）→ 写槽 RequirementDocPath → 销毁临时父。
    /// 主 agent 本体（持未对齐 grill 槽）调用。
    /// </summary>
    [ToolFunction("主 agent 委托 grill 对齐完成：客观守门（需求文档非空）→ 写需求文档路径到委托槽 → 销毁临时父。主 agent 对齐中调用；skip=true 跳过对齐降级为直接执行（委托者不可达时）。")]
    public static ToolResult CompleteAlignment(
        [ToolParameter("归属委托 ID（主 agent 持多个 grill 委托时指定，可空；单委托可省略）")] string? delegationId = null,
        [ToolParameter("是否跳过对齐（委托者不可达、无法克隆临时父时降级为直接执行不验收）。默认 false")] bool skip = false,
        ToolCallContext context = null!)
    {
        var agent = context.Agent;

        // 主 agent 间委托 grill 对齐完成分支（B 本体调用，2026-08-24）：守门 -> 写槽 RequirementDocPath -> 销毁临时父；
        // skip=true 时跳过对齐降级为直接执行（严重 #4）。
        if (agent.IsMainAgent && agent.GetModule<MainAgentGrillModule>() is { } mainGrill)
        {
            try
            {
                if (skip)
                    mainGrill.SkipAlignment(delegationId);
                else
                    mainGrill.CompleteAlignment(delegationId: delegationId);
            }
            catch (Exception ex)
            {
                return ToolResult.Error(context.ToolCallId, ex.Message);
            }
            return ToolResult.Success(context.ToolCallId, """{"phase":"completed","aligned":true}""");
        }

        return ToolResult.Error(context.ToolCallId, "非主 agent 对齐中，无法调用 CompleteAlignment");
    }

    /// <summary>
    /// 预览实现阶段 Role 的能力--可用的委托类型和工具列表（名称+描述，无 schema）。
    /// 帮助对齐阶段了解 SwitchToImplementation 切换后的能力范围。
    /// </summary>
    [ToolFunction("预览实现阶段的 Role 能力：可用的委托类型和工具列表（名称+描述）。帮助了解切换后的能力范围。")]
    public static ToolResult PreviewImplementationCapabilities(ToolCallContext context = null!)
    {
        var agent = context.Agent;

        var grillDelegation = agent.GetModule<GrillDelegationModule>();
        if (grillDelegation is null)
            return ToolResult.Error(context.ToolCallId, "GrillDelegationModule 未注册--非 grill 模式？");

        var boundRoleDef = RoleDefinitionRegistry.Get(grillDelegation.BoundRoleId);
        if (boundRoleDef is null)
            return ToolResult.Error(context.ToolCallId,
                $"实现阶段 Role '{grillDelegation.BoundRoleId}' 未注册");

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"实现阶段 Role: {boundRoleDef.Name} ({boundRoleDef.RoleId})");
        sb.AppendLine();

        // 可用委托类型
        sb.AppendLine("## 可用委托类型");
        if (boundRoleDef.AllowedDelegationTypes.Count > 0)
        {
            foreach (var typeId in boundRoleDef.AllowedDelegationTypes)
            {
                var def = DelegationTypeRegistry.Get(typeId);
                if (def is not null)
                    sb.AppendLine($"- {def.Name} ({typeId}): {def.Description}");
                else
                    sb.AppendLine($"- {typeId}: (未注册)");
            }
        }
        else
        {
            sb.AppendLine("(无委托能力--不可发起子委托)");
        }
        sb.AppendLine();

        // 可用工具
        sb.AppendLine("## 可用工具");
        foreach (var toolName in boundRoleDef.AllowedToolNames)
        {
            var tool = agent.ToolRegistry?.GetToolFromAnyProvider(toolName);
            if (tool is not null)
                sb.AppendLine($"- {tool.Name}: {tool.Description}");
            else
                sb.AppendLine($"- {toolName}: (未注册)");
        }

        return ToolResult.Success(context.ToolCallId, sb.ToString());
    }

    // ═══════════════════════════════════════════
    //  验收触发已迁移至 SubmitReport 拦截
    //  grill Implementation 阶段成功类汇报由 GrillBackendSystem.TryInterceptReportAsync 拦截触发验收，
    //  不再需要显式 RequestCompletionReview 工具（已删除）。
    //  ═══════════════════════════════════════════

    // ═══════════════════════════════════════════
    //  临时父工具（GrillAnswererModule 贡献可见性）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 本轮回答完成--解除子 agent AskQuestion 的阻塞。
    /// </summary>
    [ToolFunction("声明本轮回答完成，解除子 agent 的提问阻塞。调用前确保已写入 CONTEXT/实现文档。")]
    public static ToolResult AnswerComplete(ToolCallContext context = null!)
    {
        var agent = context.Agent;

        var answerer = agent.GetModule<GrillAnswererModule>();
        if (answerer is null)
            return ToolResult.Error(context.ToolCallId, "GrillAnswererModule 未注册--非临时父？");

        if (answerer.AnswerSignal is null)
            return ToolResult.Error(context.ToolCallId, "无待解除的提问信号--请等待子 agent 的下一个提问后再调用");

        // 已完成则不重复解除（防止临时父在额外轮次中重复调用）
        if (answerer.AnswerSignal.Task.IsCompleted)
            return ToolResult.Error(context.ToolCallId, "提问信号已解除--请勿重复调用 AnswerComplete，等待子 agent 的下一个提问");

        // QI22：直接解除子 agent 阻塞（删 SetLayerAsync + SetLayerCompletionCallback 时序 hack——
        // 步骤机下时序由 AskQuestion 工具内部 await 保证）
        answerer.AnswerSignal.TrySetResult(true);

        return ToolResult.Success(context.ToolCallId, """{"completed":true}""");
    }

    // ═══════════════════════════════════════════
    //  验收者工具（GrillReviewerModule 贡献可见性）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 验收确认--原样确认子 agent 提交的汇报并终止子 agent。
    /// 汇报内容（reportTypeId + reportJson）取自子 agent GrillBackendModule 暂存的 PendingReport，
    /// 验收者不可修改（只能确认/驳回），保证子 agent 提交的汇报 100% 原样提交。
    /// 经子 agent 的 DelegationModule 定位父侧后端模块 -> WriteReport(PendingReport) + LinkedCts.Cancel。
    /// 信号 TrySetResult(Accepted)。
    /// </summary>
    [ToolFunction("验收确认：原样确认子 agent 提交的汇报并终止子 agent。审查通过后调用（汇报内容不可修改）。")]
    public static ToolResult AcceptAndReport(ToolCallContext context = null!)
    {
        var agent = context.Agent;

        var reviewerModule = agent.GetModule<GrillReviewerModule>();
        if (reviewerModule is null)
            return ToolResult.Error(context.ToolCallId, "GrillReviewerModule 未注册--非验收者？");

        if (reviewerModule.ReviewSignal is null)
            return ToolResult.Error(context.ToolCallId, "无待解除的验收信号--请等待子 agent 的下一个验收请求后再调用");

        if (reviewerModule.ReviewSignal.Task.IsCompleted)
        {
            if (reviewerModule.ReviewSignal.Task.IsCanceled)
            {
                reviewerModule.ReviewSignal = null;
                return ToolResult.Error(context.ToolCallId,
                    "验收信号已被系统取消（验收者空闲超时）。请等待子 agent 重新发起验收请求。");
            }
            return ToolResult.Error(context.ToolCallId, "验收信号已解除--请勿重复调用 AcceptAndReport");
        }

        // 经 ChildAgentId 定位子 agent -> 读子 agent GrillBackendModule 暂存的 PendingReport
        var childAgentId = reviewerModule.ChildAgentId;
        if (childAgentId is null)
            return ToolResult.Error(context.ToolCallId, "ChildAgentId 为空--无法定位子 agent");

        var childAgent = AgentRegistry.Get(Guid.Parse(childAgentId));
        if (childAgent is null || childAgent.IsDestroyed)
            return ToolResult.Error(context.ToolCallId, "子 agent 不存在或已销毁");

        // 读 PendingReport（子 agent 通过 SubmitReport 提交、被拦截暂存的汇报）
        var grillBackend = childAgent.GetModules<GrillBackendModule>().FirstOrDefault();
        if (grillBackend is null
            || string.IsNullOrEmpty(grillBackend.PendingReportTypeId)
            || string.IsNullOrEmpty(grillBackend.PendingReportJson))
            return ToolResult.Error(context.ToolCallId, "无待确认的汇报（PendingReport 缺失）--子 agent 可能尚未提交汇报");

        var pendingReportTypeId = grillBackend.PendingReportTypeId;
        var pendingReportJson = grillBackend.PendingReportJson;

        var dm = childAgent.GetModule<DelegationModule>();
        if (dm is null)
            return ToolResult.Error(context.ToolCallId, "子 agent 无 DelegationModule");

        // 写汇报（原样确认，写子 agent 自己的 DelegationModule）-> 解除子 agent 阻塞（Accepted）-> 销毁验收者 -> Cancel LinkedCts
        // 顺序关键：① TrySetResult 必须在 Cancel 之前（否则子工具 ct 取消经 timeoutCts 回调把 signal 置 Canceled，await 抛异常）；
        // ② DestroyReviewer 必须在 Cancel 之前——否则 Cancel 触发子 agent OCE → 其句柄 DisposeInternal 时验收者句柄仍挂在
        //    子 agent MainHandle 下，HandleTreeDictionary.RemoveChild 的「先子后父」检测抛 InvalidOperationException，
        //    ExecuteAsync 落入 catch(Exception) 报 Failure，覆盖验收通过的 Success 汇报（问题3 根因）。
        dm.WriteReport(pendingReportTypeId, pendingReportJson);
        reviewerModule.ReviewSignal.TrySetResult(ReviewResult.AcceptedResult);

        // 清理 PendingReport + 销毁验收者（验收通过，不再需要；先释放验收者句柄再取消子 agent）
        grillBackend.PendingReportTypeId = null;
        grillBackend.PendingReportJson = null;
        grillBackend.GetSystem<GrillBackendSystem>()?.DestroyReviewer();

        dm.LinkedCts.Cancel();

        var resultJson = System.Text.Json.JsonSerializer.Serialize(new { accepted = true, reportType = pendingReportTypeId });
        return ToolResult.Success(context.ToolCallId, resultJson);
    }

    /// <summary>
    /// 验收驳回--将反馈返回给子 agent，并销毁验收者。
    /// 信号 TrySetResult(Rejected(feedback)) 后销毁自身（每轮独立克隆，下一轮 SubmitReport 拦截时重建）。
    /// 子 agent 的 SubmitReport（TryInterceptReportAsync）await 返回后将 feedback 作为 ToolResult 内容返回，
    /// 经 ToolExecutionSystem 写入对话历史。
    /// </summary>
    [ToolFunction("验收驳回，将修改建议反馈给子 agent。子 agent 收到反馈后继续修改并重新请求验收。")]
    public static ToolResult RejectWithFeedback(
        [ToolParameter("驳回原因和修改建议（具体引用需求条目和产物位置）")] string feedback,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(feedback))
            return ToolResult.Error(context.ToolCallId, "缺少参数: feedback");

        var agent = context.Agent;

        var reviewerModule = agent.GetModule<GrillReviewerModule>();
        if (reviewerModule is null)
            return ToolResult.Error(context.ToolCallId, "GrillReviewerModule 未注册--非验收者？");

        if (reviewerModule.ReviewSignal is null)
            return ToolResult.Error(context.ToolCallId, "无待解除的验收信号--请等待子 agent 的下一个验收请求后再调用");

        if (reviewerModule.ReviewSignal.Task.IsCompleted)
        {
            // 信号被取消（监控/超时），非正常 Accept/Reject 设置--清理引用并返回明确错误
            if (reviewerModule.ReviewSignal.Task.IsCanceled)
            {
                reviewerModule.ReviewSignal = null;
                return ToolResult.Error(context.ToolCallId,
                    "验收信号已被系统取消（验收者空闲超时）。请等待子 agent 重新发起验收请求。");
            }
            return ToolResult.Error(context.ToolCallId, "验收信号已解除--请勿重复调用 RejectWithFeedback");
        }

        // 解除子 agent 阻塞（Rejected + feedback）
        reviewerModule.ReviewSignal.TrySetResult(ReviewResult.Rejected(feedback));

        // 销毁验收者（每轮独立克隆--驳回后销毁，下一轮 SubmitReport 拦截时重建）
        // 顺序关键：先 TrySetResult 再销毁（与 AcceptAndReport 一致），确保子 agent 的 await 先解除。
        var childAgentId = reviewerModule.ChildAgentId;
        if (childAgentId is not null)
        {
            var childAgent = AgentRegistry.Get(Guid.Parse(childAgentId));
            if (childAgent is not null && !childAgent.IsDestroyed)
            {
                var grillBackend = childAgent.GetModules<GrillBackendModule>().FirstOrDefault();
                grillBackend?.GetSystem<GrillBackendSystem>()?.DestroyReviewer();
            }
        }

        return ToolResult.Success(context.ToolCallId,
            """{"rejected":true}""");
    }

    // ═══════════════════════════════════════════
    //  主 agent 间委托 grill 验收方工具（ReviewerContextModule 持有，2026-08-24）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 主 agent 委托 grill 验收确认——原样确认目标主 agent 的汇报并路由回委托者（目标主 agent 不终止）。
    /// 读目标主 agent MainAgentGrillModule 暂存的 PendingReport，写目标主 agent DelegationModule + 跨 AT 路由 + 销毁双克隆。
    /// </summary>
    [ToolFunction("主 agent 委托 grill 验收确认：原样确认目标主 agent 提交的汇报并路由回委托者（目标主 agent 不终止）。审查通过后调用。")]
    public static ToolResult AcceptDelegationReport(ToolCallContext context = null!)
    {
        var agent = context.Agent;

        var reviewerContext = agent.GetModule<ReviewerContextModule>();
        if (reviewerContext is null)
            return ToolResult.Error(context.ToolCallId, "非主 agent 委托验收方，无法调用 AcceptDelegationReport");

        var target = AgentRegistry.Get(reviewerContext.TargetMainAgentId);
        if (target is null || target.IsDestroyed)
            return ToolResult.Error(context.ToolCallId, "目标主 agent 不存在或已销毁");

        var grill = target.GetModule<MainAgentGrillModule>();
        if (grill is null)
            return ToolResult.Error(context.ToolCallId, "目标主 agent 缺少 MainAgentGrillModule");

        try
        {
            grill.AcceptReport();
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }

        return ToolResult.Success(context.ToolCallId, """{"accepted":true}""");
    }

    /// <summary>
    /// 主 agent 委托 grill 验收驳回——反馈异步注入目标主 agent（目标主 agent 空闲时重新处理）。
    /// 清 PendingReport + 销毁双克隆 + SubmitSystemInput 注入反馈。
    /// </summary>
    [ToolFunction("主 agent 委托 grill 验收驳回：将修改建议异步注入目标主 agent 上下文，目标主 agent 空闲时重新处理。")]
    public static ToolResult RejectDelegationFeedback(
        [ToolParameter("驳回原因和修改建议（具体引用需求条目和产物位置）")] string feedback,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(feedback))
            return ToolResult.Error(context.ToolCallId, "缺少参数: feedback");

        var agent = context.Agent;

        var reviewerContext = agent.GetModule<ReviewerContextModule>();
        if (reviewerContext is null)
            return ToolResult.Error(context.ToolCallId, "非主 agent 委托验收方，无法调用 RejectDelegationFeedback");

        var target = AgentRegistry.Get(reviewerContext.TargetMainAgentId);
        if (target is null || target.IsDestroyed)
            return ToolResult.Error(context.ToolCallId, "目标主 agent 不存在或已销毁");

        var grill = target.GetModule<MainAgentGrillModule>();
        if (grill is null)
            return ToolResult.Error(context.ToolCallId, "目标主 agent 缺少 MainAgentGrillModule");

        try
        {
            grill.RejectReport(feedback);
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }

        return ToolResult.Success(context.ToolCallId, """{"rejected":true}""");
    }

    // ═══════════════════════════════════════════
    //  文档编辑已移除--agent 使用标准文件工具（WriteFile/ReplaceInFile/OpenFileWindow）操作文档。
    //  文档路径由 DocManagerModule.Build() 注入位置提示。
    //  CONTEXT 工具（WriteContext/WriteContextMap/AppendContext/AppendContextMap/ReplaceInContext/ReplaceInContextMap）
    //  已拆至 context 包（ContextTools，2026-08-09 工具包拆分）。
    // ═══════════════════════════════════════════
}
