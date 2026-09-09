using Orange.Ams;
using Orange.Ams.Handles;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 多 AT 并发冒烟测试（S10）——验证两个独立 AT 并存时句柄隔离、生命周期操作不越界。
/// 对应 grill/ui-at-center R6「多 AT 同时运行、并发无冲突」的核心不变量。
/// 说明：UI 层（per-AT 记忆/信号分流）依赖 Avalonia，测试项目不引用 UI，故冒烟聚焦内核/app 层的并发正确性。
/// </summary>
public class MultiAtSmokeTests
{
    [Fact]
    public void 两个AT并存_句柄与根句柄相互独立()
    {
        var a1 = TestAgentFactory.Create();
        var a2 = TestAgentFactory.Create();
        a1.IsMainAgent = true;
        a2.IsMainAgent = true;

        // 各自独立 AT 实例 + 根句柄
        Assert.NotSame(a1.AgentTask, a2.AgentTask);
        Assert.NotSame(a1.AgentTask!.RootHandle, a2.AgentTask!.RootHandle);

        // AT 主 agent 指向各自主 agent（S2 IsOwnAtAgent 判定的前提）
        Assert.Same(a1, a1.AgentTask.MainAgent);
        Assert.Same(a2, a2.AgentTask.MainAgent);

        // 两个主 agent 均已注册（可被 UI AT 栏枚举）
        Assert.NotNull(AgentRegistry.Get(a1.Id));
        Assert.NotNull(AgentRegistry.Get(a2.Id));
    }

    [Fact]
    public void 单AT停止_不越界影响其他AT()
    {
        var a1 = TestAgentFactory.Create();
        var a2 = TestAgentFactory.Create();
        a1.IsMainAgent = true;
        a2.IsMainAgent = true;

        a1.AgentTask!.StopAll();

        // StopAll = 全局同步中止（非销毁）；a2 不受影响
        Assert.False(a1.IsDestroyed);
        Assert.False(a2.IsDestroyed);
        Assert.NotNull(AgentRegistry.Get(a2.Id));
    }

    [Fact]
    public void 主Agent引用_区分两个AT()
    {
        var a1 = TestAgentFactory.Create();
        var a2 = TestAgentFactory.Create();
        a1.IsMainAgent = true;
        a2.IsMainAgent = true;

        // RootHandle 的 TargetAgent 指向各自主 agent（读档/句柄定位依赖）
        Assert.Same(a1, a1.AgentTask!.RootHandle.TargetAgent);
        Assert.Same(a2, a2.AgentTask!.RootHandle.TargetAgent);
    }
}
