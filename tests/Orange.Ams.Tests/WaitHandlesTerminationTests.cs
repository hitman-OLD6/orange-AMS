using Orange.Ams.Steps;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// WaitHandlesStep 委托完成终止判定回归测试（2026-08-19，grill 验收通过修复）：
/// 子 agent 已提交汇报（DelegationModule.HasReport=true，grill 验收者 AcceptAndReport 原样确认 / 多 agent SubmitReport）
/// → 工具完成后直接 Terminated（StepResult.Done）投 Idle 退出，不进入 BuildContext→Request 空跑轮；
/// Rejected 路径不写汇报（HasReport=false）→ 正常进 BuildContext 恢复流程。
/// </summary>
public class WaitHandlesTerminationTests
{
    [Fact]
    public async Task 已提交汇报_工具完成后_返回Done终止()
    {
        var owner = TestAgentFactory.Create();
        var dm = new DelegationModule("del-1", "CodeAnalysis", "formatted", new CancellationTokenSource(), Guid.Empty);
        dm.Register(owner);
        dm.WriteReport("Success", """{"result":"ok"}""");

        var step = new WaitHandlesStep(owner);
        var result = await step.RunAsync(CancellationToken.None);

        Assert.True(result.Terminated, "已提交汇报的子 agent 应直接终止（不进入收尾轮空跑）");
    }

    [Fact]
    public async Task 未提交汇报_工具完成后_正常进BuildContext()
    {
        var owner = TestAgentFactory.Create();

        var step = new WaitHandlesStep(owner);
        var result = await step.RunAsync(CancellationToken.None);

        Assert.False(result.Terminated);
        Assert.Equal(StepIds.BuildContext, result.NextStepId);
    }

    [Fact]
    public async Task 无委托模块_工具完成后_正常进BuildContext()
    {
        var owner = TestAgentFactory.Create();

        var step = new WaitHandlesStep(owner);
        var result = await step.RunAsync(CancellationToken.None);

        Assert.False(result.Terminated);
        Assert.Equal(StepIds.BuildContext, result.NextStepId);
    }
}
