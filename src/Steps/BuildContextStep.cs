using Orange.Ams.AiService;
using Orange.Ams.Serialization;

namespace Orange.Ams.Steps;

/// <summary>
/// 构建上下文步骤（需求 R13 步骤 2，QI9a）——完整构建上下文：
/// contextBuild.Execute() 产出 AiRequest + selection.BuildContext() 产出 AiRequestContext，
/// 两者存共享状态槽（Q4c），供 RequestStep 消费。
/// </summary>
public sealed class BuildContextStep : Step
{
    public BuildContextStep(Agent owner) : base(owner) { }

    public override Task<StepResult> RunAsync(CancellationToken ct)
    {
        // R4 修复（超时汇报死锁修复）：快照进入构建前的汇报标志——
        // 区分「汇报驱动进入的构建（本轮已消费，构建后清零）」与「构建期间新到汇报（保留标志，下轮再构建消费）」。
        var hadChildReport = Owner.AgentFlow!.ChildReportArrived;

        // R11（汇报提示强化）：本轮由汇报驱动时，在对话记录里追加一条简短用户输入提示，
        // 让父 agent 明确感知「已收到汇报」。放在 Execute() 之前，保证与汇报同轮注入（幂等：仅汇报驱动轮次追加一次）。
        if (hadChildReport)
            Owner.Conversation!.AddUserInput("已接收到子 Agent 的汇报，请查看上下文中的「委托汇报」。");

        var aiRequest = Owner.ContextManager!.BuildSystem!.Execute();
        var ctx = Owner.AiService!.SelectionSystem!.BuildContext(aiRequest);

        // R14 阶段4补充：构建上下文（汇报已注入）后清零子句柄汇报到达标志。
        // R4 修复：仅当「进入前已置位」（本轮由汇报驱动，已消费）才清零；
        // 构建期间新到汇报保留标志，委托者回 WaitInputStep 后下轮再构建消费，避免信号+数据双丢后永久挂起。
        if (hadChildReport)
            Owner.AgentFlow!.ClearChildReportArrived();

        // QI9a：完整构建结果经共享状态槽传递（Q4c）
        Owner.AgentFlow!.CurrentAiRequest = aiRequest;
        Owner.AgentFlow!.CurrentAiRequestContext = ctx;

        // 上下文窗口占用量统计：估算组装后的完整上下文 token 量（UI 每次请求后经桥接层读取）
        Owner.AgentFlow!.CurrentContextTokenEstimate =
            TokenEstimator.EstimateTokens(aiRequest.Messages, aiRequest.Tools);

        return Task.FromResult(StepResult.Next(StepIds.Request));
    }

    /// <inheritdoc />
    /// <remarks>归档片段：本轮请求对象已构建（请求轮中断恢复由 StepId 映射到 BuildContext 重走）。</remarks>
    public override void Archive(ArchiveWriter writer)
        => writer.Write("contextBuilt", Owner.AgentFlow?.CurrentAiRequest is not null);
}
