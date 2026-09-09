using Orange.Ams.AiService;
using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// LPP AdvancePhase 状态一致性测试。
/// 复现：Phase 5（Aftermath）调用 AdvancePhase 后 Role 与 CurrentPhaseIndex 失配，
/// 导致再次调用跳过 Phase 1 直接进入 Phase 2。
/// </summary>
public class LppAdvancePhaseTests
{
    private static readonly PhaseManagementConfig LppConfig = LppDailyRole.Definition.PhaseConfig!;

    private static Agent CreateLppAgent(string initialRoleId)
    {
        // 注册 LPP 六角色
        RoleDefinitionRegistry.Register(LppDailyRole.Definition);
        RoleDefinitionRegistry.Register(LppInfoRole.Definition);
        RoleDefinitionRegistry.Register(LppPlanningRole.Definition);
        RoleDefinitionRegistry.Register(LppExecutionRole.Definition);
        RoleDefinitionRegistry.Register(LppReviewRole.Definition);
        RoleDefinitionRegistry.Register(LppAftermathRole.Definition);

        var roleDef = RoleDefinitionRegistry.Get(initialRoleId)!;
        var manager = new AiServiceManager();
        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(roleDef),
            new InstructionModule(),
            new ContextManagerModule(),
            new ConversationModule(),
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),
            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule());
        var agent = AgentBuilder.Create(options);

        var phaseMgmt = new PhaseManagementModule(LppConfig);
        phaseMgmt.Register(agent);
        agent.ContextManager!.RegisterContributor(phaseMgmt);
        return agent;
    }

    [Fact]
    public void TryAdvance_FromAftermathPhase5_SwitchesToPhase1InSync()
    {
        var agent = CreateLppAgent("LppAftermathRole");
        var phaseMgmt = agent.GetModule<PhaseManagementModule>()!;
        SetPhaseIndex(phaseMgmt, 5); // 模拟已推进到 Phase 5（Aftermath）

        Assert.Equal("LppAftermathRole", agent.Role!.RoleId);

        var (success, error) = phaseMgmt.TryAdvance();

        Assert.True(success, $"TryAdvance 失败: {error}");
        // 正常路径：Role 与 CurrentPhaseIndex 同步推进到 Phase 1
        Assert.Equal("LppInfoRole", agent.Role!.RoleId);
        Assert.Equal(1, phaseMgmt.CurrentPhaseIndex);
    }

    [Fact]
    public void TryAdvance_WhenRolePhaseDesynced_UsesAuthoritativePhaseIndex()
    {
        var agent = CreateLppAgent("LppAftermathRole");
        var phaseMgmt = agent.GetModule<PhaseManagementModule>()!;
        SetPhaseIndex(phaseMgmt, 5); // 模拟已推进到 Phase 5（Aftermath）

        // 模拟失配：Role 已切到 Phase 1（LppInfoRole），但 CurrentPhaseIndex 停在 Phase 5。
        // 该失配可能由内部委托 RoleSwitchSignal 竞态 / 半执行切换产生。
        agent.Role!.SwitchRole("LppInfoRole");

        var (success, error) = phaseMgmt.TryAdvance();

        Assert.True(success, $"TryAdvance 失败: {error}");
        // 修复后：以 CurrentPhaseIndex（权威状态）为推进依据 -> 从 Phase 5 出发推进到 Phase 1，
        // Role 被自愈纠正为 LppInfoRole，不跳阶段
        Assert.Equal("LppInfoRole", agent.Role!.RoleId);
        Assert.Equal(1, phaseMgmt.CurrentPhaseIndex);
    }

    [Fact]
    public void TryAdvance_SecondCallWithinWindow_IsRejected()
    {
        var agent = CreateLppAgent("LppAftermathRole");
        var phaseMgmt = agent.GetModule<PhaseManagementModule>()!;
        SetPhaseIndex(phaseMgmt, 5); // 模拟已推进到 Phase 5（Aftermath）

        // 第一次推进成功
        var (s1, e1) = phaseMgmt.TryAdvance();
        Assert.True(s1, $"第一次推进失败: {e1}");
        Assert.Equal("LppInfoRole", agent.Role!.RoleId);
        Assert.Equal(1, phaseMgmt.CurrentPhaseIndex);

        // 防抖窗口内再次调用（同轮重复/上下文未刷新前）被拒绝，不跳阶段
        var (s2, e2) = phaseMgmt.TryAdvance();
        Assert.False(s2);
        Assert.NotNull(e2);
        Assert.Contains("已推进", e2);
        Assert.Equal("LppInfoRole", agent.Role!.RoleId);
        Assert.Equal(1, phaseMgmt.CurrentPhaseIndex);
    }

    [Fact]
    public void TryAdvance_AfterBuild_CanAdvanceAgain()
    {
        var agent = CreateLppAgent("LppAftermathRole");
        var phaseMgmt = agent.GetModule<PhaseManagementModule>()!;
        SetPhaseIndex(phaseMgmt, 5); // 模拟已推进到 Phase 5（Aftermath）

        var (s1, e1) = phaseMgmt.TryAdvance();
        Assert.True(s1, $"第一次推进失败: {e1}");

        // 模拟下一轮上下文构建（清除防抖标志）
        var operations = new ContextOperationContainer();
        phaseMgmt.Build(operations, new BuildContext());

        // 防抖解除后可从 Phase 1 正常推进到 Phase 2
        var (s2, e2) = phaseMgmt.TryAdvance();
        Assert.True(s2, $"第二次推进失败: {e2}");
        Assert.Equal("LppPlanningRole", agent.Role!.RoleId);
        Assert.Equal(2, phaseMgmt.CurrentPhaseIndex);
    }

    private static void SetPhaseIndex(PhaseManagementModule module, int index)
    {
        var field = typeof(PhaseManagementModule).GetField(
            "<CurrentPhaseIndex>k__BackingField",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        field!.SetValue(module, index);
    }
}
