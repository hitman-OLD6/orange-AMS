using Orange.Ams.Serialization;

namespace Orange.Ams.Steps;

/// <summary>
/// 解析步骤（需求 R13 步骤 4）--解析回复 + 发 ReplyReadyEvent + 决定下一步：
/// 纯文本 -> WaitInput；工具调用 -> WaitHandles（P3 实现登记活跃句柄名单）。
/// D2 门控（ADR 0038）：grill 临时 agent（GrillAnswererModule/GrillReviewerModule）纯文本回复强制重试。
/// </summary>
public sealed class ParseStep : Step
{
    /// <summary>D2：grill 临时 agent 强制重试计数（ADR 0038，有工具调用时重置为 0）。</summary>
    private int _grillTempRetryCount;

    /// <summary>空回复连续空闲计数（阶段6，DelegationFlowMonitor 正常空闲检测收编）。有工具调用时重置。</summary>
    private int _consecutiveIdle;

    /// <summary>空回复累计空闲计数（阶段6）。有工具调用时重置。</summary>
    private int _totalIdle;

    private const int MaxConsecutiveIdle = 3;
    private const int MaxTotalIdle = 5;

    public ParseStep(Agent owner) : base(owner) { }

    public override async Task<StepResult> RunAsync(CancellationToken ct)
    {
        var aiResponse = Owner.AgentFlow!.CurrentAiResponse!;
        var parseResult = await Owner.Conversation!.ParseSystem!.ParseAsync(aiResponse, ct).ConfigureAwait(false);

        // 业务级事件（步骤投递）
        Owner.AgentFlow!.PostFlowEvent(new ReplyReadyEvent(parseResult.Entry));

        if (parseResult.HasToolCalls)
        {
            _grillTempRetryCount = 0; // 有工具调用，重置 D2 计数
            _consecutiveIdle = 0;     // 有工具调用，重置空回复计数
            _totalIdle = 0;
            // P3：登记本轮 tool 句柄到活跃句柄名单 → 进入 WaitHandlesStep 等待全部完成
            foreach (var h in parseResult.ToolHandles)
                Owner.AgentFlow!.RegisterActiveToolHandle(h);
            return StepResult.Next(StepIds.WaitHandles);
        }

        // D2 门控（ADR 0038）：grill 临时 agent（存在 GrillAnswererModule/GrillReviewerModule）纯文本回复强制重试。
        // Q4 修正：信号已解除（AnswerComplete/AcceptAndReport/RejectWithFeedback 已调用）后的纯文本
        // 是合法空闲态（答完问题等下一提问/审查请求），放行；其余（未收到信号=null 或信号未完成）仍强制重试。
        var isGrillTemp = Owner.GetModule<GrillAnswererModule>() is not null
                       || Owner.GetModule<GrillReviewerModule>() is not null;
        var answerSig = Owner.GetModule<GrillAnswererModule>()?.AnswerSignal;
        var reviewSig = Owner.GetModule<GrillReviewerModule>()?.ReviewSignal;
        var signalResolved =
            (answerSig is not null && answerSig.Task.IsCompleted)
         || (reviewSig is not null && reviewSig.Task.IsCompleted);
        if (isGrillTemp && !signalResolved && _grillTempRetryCount < 2 /* MaxGrillTempRetries */)
        {
            _grillTempRetryCount++;
            Owner.Conversation!.AddUserInput("本轮回复未包含工具调用");
            // 回 BuildContext 重新构建上下文（提醒进下一轮请求）；Next(Request) 会跳过上下文重建，提醒不进请求
            return StepResult.Next(StepIds.BuildContext);
        }
        _grillTempRetryCount = 0;

        // 空回复检测（阶段6 + 主 agent 间委托 Q5 扩展 2026-08-24）：
        // - 子 agent（IsMainAgent=false）：空回复计数 + nag；达阈值（非宽限期）写 Failure 汇报自然收敛，不 ct 取消。
        // - 主 agent（IsMainAgent=true）：仅持未完成委托槽 + 系统输入（nag/新委托）唤醒的轮次空回复才 nag
        //   （连续超阈值后退避，不写 Failure——主 agent 不终止）。
        //   用户输入唤醒后的纯文本回复 = 正常回复用户，不 nag（Q5 修正，避免误判回复用户为偷懒而 nag 空转、延迟汇报注入）。
        var delegation = Owner.GetModule<DelegationModule>();
        if (delegation is not null)
        {
            if (!Owner.IsMainAgent)
            {
                HandleIdleReply(delegation);
            }
            else if (delegation.GetSlots().Any(s => !s.HasReport) && !Owner.AgentFlow!.LastInputWasUser)
            {
                HandleMainAgentIdleReply();
            }
        }

        // 纯文本：回空闲（WaitInput）
        return StepResult.Next(StepIds.WaitInput);
    }

    /// <summary>
    /// 空回复计数 + nag（阶段6，QI36a=a：DelegationFlowMonitor 正常空闲检测收编）。
    /// 达阈值 3/5 分流：宽限期内仅 nag + 重置（cancel 权归宽限期 Timer）；非宽限期写 Failure 汇报经 HasReport 自然收敛（Q33=a 不 ct 取消）。
    /// nag 走 SubmitSystemInput（忙碌暂存，回 WaitInput 冲洗，与 ReportExtractionModule 超时提示同通道）。
    /// </summary>
    private void HandleIdleReply(DelegationModule delegation)
    {
        _consecutiveIdle++;
        _totalIdle++;

        var inGracePeriod = Owner.GetModule<ReportExtractionModule>() is { IsInGracePeriod: true };

        if (_consecutiveIdle >= MaxConsecutiveIdle || _totalIdle >= MaxTotalIdle)
        {
            if (inGracePeriod)
            {
                // 宽限期内达阈值：仅 nag + 重置计数（避免高频 nag，等待自主 SubmitReport 或宽限期到期兜底）
                _consecutiveIdle = 0;
                _totalIdle = 0;
                Owner.AgentFlow!.SubmitSystemInput("你已空闲且委托已超时。请立即调用 SubmitReport 提交汇报。其他工具已被禁用。");
            }
            else
            {
                // 非宽限期达阈值：写 Failure 汇报（流程经 HasReport 自然收敛，不 ct 取消）
                delegation.WriteReport("Failure",
                    """{"error":"委托空闲超时","summary":"子 agent 连续空闲超过阈值且未提交汇报"}""");
            }
        }
        else if (inGracePeriod)
        {
            // 宽限期内未达阈值：没收专用提示
            Owner.AgentFlow!.SubmitSystemInput("你已空闲且委托已超时。请继续处理或立即调用 SubmitReport 提交汇报。");
        }
        else
        {
            // 非宽限期未达阈值：通用提醒 nag
            Owner.AgentFlow!.SubmitSystemInput("你已空闲，请继续执行任务；若已完成，请调用 SubmitReport 提交汇报。");
        }
    }

    /// <summary>
    /// 主 agent 空回复 nag（Q5 裁定 b，2026-08-24）：持未完成委托槽时空回复不再视为合法空闲。
    /// 连续空回复超阈值后退避（停止 nag，静默回空闲；计数保留，有工具调用时归零恢复）。
    /// 主 agent 不终止，无 Failure 收敛（槽与"先完成委托"提示持续在场）。
    /// </summary>
    private void HandleMainAgentIdleReply()
    {
        _consecutiveIdle++;
        if (_consecutiveIdle > MaxConsecutiveIdle)
            return; // 退避：连续空回复超过阈值，停止 nag（计数保持，有工具调用/外部输入时归零恢复）
        Owner.AgentFlow!.SubmitSystemInput("你有未完成的委托。请优先完成委托，完成后调用 SubmitReport 提交汇报。");
    }

    /// <summary>重置空回复 nag 计数（外部用户输入到达时由 AgentFlowModule 调用，Q5 裁定 b——退避后重新激活 nag）。</summary>
    internal void ResetIdleNudge()
    {
        _consecutiveIdle = 0;
        _totalIdle = 0;
    }

    /// <inheritdoc />
    /// <remarks>归档片段：本轮回复已解析并投递 ReplyReadyEvent；请求轮中断（未写历史）时为空片段。
    /// 工具句柄名单由 WaitHandlesStep.Archive 承载，此处不重复。</remarks>
    public override void Archive(ArchiveWriter writer)
    {
        // 本轮回复未写历史时为空片段（无额外在途状态需要暂存）
    }
}
