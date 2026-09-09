using System.Reflection;

using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// LPP 阶段边界提示注入测试（grill/lpp-phase-boundary-notice）。
/// EnterDevelopmentCycle / ReturnToDaily 成功切换时向对话历史注入边界提示，
/// 框定"两个提示之间的用户输入面向开发循环（Phase 1-5）角色"。
/// 归属 RoleId = LppDailyRole，仅 Phase 0 可见；序号"第 N 次进入/退出"持久化。
/// </summary>
public class PhaseBoundaryNoticeTests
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
    public void EnterDevelopmentCycle_InjectsEntryBoundaryNotice()
    {
        var agent = CreateLppAgent("LppDailyRole");
        var phaseMgmt = agent.GetModule<PhaseManagementModule>()!;

        var (success, error) = phaseMgmt.TryEnterDevelopmentCycle();

        Assert.True(success, $"TryEnterDevelopmentCycle 失败: {error}");
        Assert.Equal("LppInfoRole", agent.Role!.RoleId);
        Assert.Equal(1, phaseMgmt.CurrentPhaseIndex);

        var notices = GetBoundaryNotices(agent);
        Assert.Single(notices);
        Assert.Contains("入口", notices[0]);
        Assert.Contains("第 1 次", notices[0]);
    }

    [Fact]
    public void ReturnToDaily_InjectsExitBoundaryNotice()
    {
        var agent = CreateLppAgent("LppDailyRole");
        var phaseMgmt = agent.GetModule<PhaseManagementModule>()!;

        // 进入开发循环（第 1 次）→ 模拟推进到验收阶段 Phase 4
        var (enterOk, enterErr) = phaseMgmt.TryEnterDevelopmentCycle();
        Assert.True(enterOk, enterErr);
        SetPhaseIndex(phaseMgmt, 4);
        agent.Role!.SwitchRole("LppReviewRole");
        SetLoopCount(phaseMgmt, 3);

        var (success, error) = phaseMgmt.TryReturnToDaily();

        Assert.True(success, $"TryReturnToDaily 失败: {error}");
        Assert.Equal("LppDailyRole", agent.Role!.RoleId);
        Assert.Equal(0, phaseMgmt.CurrentPhaseIndex);
        Assert.Equal(0, phaseMgmt.LoopCount);

        var notices = GetBoundaryNotices(agent);
        Assert.Equal(2, notices.Count);
        Assert.Contains("入口", notices[0]);
        Assert.Contains("出口", notices[1]);
        Assert.Contains("第 1 次", notices[1]);
    }

    [Fact]
    public void FailedTransition_DoesNotInject()
    {
        var agent = CreateLppAgent("LppReviewRole");
        var phaseMgmt = agent.GetModule<PhaseManagementModule>()!;
        SetPhaseIndex(phaseMgmt, 4); // 当前在验收阶段

        // Enter 失败（不在日常维护阶段）→ 不注入
        var (s1, e1) = phaseMgmt.TryEnterDevelopmentCycle();
        Assert.False(s1);
        Assert.NotNull(e1);
        Assert.Empty(GetBoundaryNotices(agent));

        // Return 成功（Phase 4 -> 0）→ 注入出口提示（第 1 次）
        var (s2, e2) = phaseMgmt.TryReturnToDaily();
        Assert.True(s2, e2);
        Assert.Single(GetBoundaryNotices(agent));

        // 再次 Return 失败（当前已在日常维护阶段）→ 不重复注入
        var (s3, _) = phaseMgmt.TryReturnToDaily();
        Assert.False(s3);
        Assert.Single(GetBoundaryNotices(agent));
    }

    [Fact]
    public void SecondCycle_UsesIncrementingCount()
    {
        var agent = CreateLppAgent("LppDailyRole");
        var phaseMgmt = agent.GetModule<PhaseManagementModule>()!;

        // 第 1 次循环：进入 → 验收 → 回归
        Assert.True(phaseMgmt.TryEnterDevelopmentCycle().success);
        SetPhaseIndex(phaseMgmt, 4);
        agent.Role!.SwitchRole("LppReviewRole");
        Assert.True(phaseMgmt.TryReturnToDaily().success);

        // 第 2 次循环：回到日常阶段后再次进入 → 验收 → 回归
        SetPhaseIndex(phaseMgmt, 0);
        agent.Role!.SwitchRole("LppDailyRole");
        Assert.True(phaseMgmt.TryEnterDevelopmentCycle().success);
        SetPhaseIndex(phaseMgmt, 4);
        agent.Role!.SwitchRole("LppReviewRole");
        Assert.True(phaseMgmt.TryReturnToDaily().success);

        var notices = GetBoundaryNotices(agent);
        Assert.Equal(4, notices.Count);
        Assert.Contains("第 1 次进入", notices[0]);
        Assert.Contains("第 1 次退出", notices[1]);
        Assert.Contains("第 2 次进入", notices[2]);
        Assert.Contains("第 2 次退出", notices[3]);
    }

    [Fact]
    public void ArchiveRoundTrip_PreservesNoticesAndCount()
    {
        var agent = CreateLppAgent("LppDailyRole");
        var phaseMgmt = agent.GetModule<PhaseManagementModule>()!;

        // 完成一次循环（第 1 次进入/退出），当前回到 Phase 0 日常维护
        Assert.True(phaseMgmt.TryEnterDevelopmentCycle().success);
        SetPhaseIndex(phaseMgmt, 4);
        agent.Role!.SwitchRole("LppReviewRole");
        Assert.True(phaseMgmt.TryReturnToDaily().success);

        // 归档
        var archiveSystem = agent.Archive!.ArchiveSystem!;
        var archiveId = archiveSystem.Archive(agent, ArchiveReason.RuntimeInterrupted);
        var store = agent.Archive!.Store;

        // 读档（先清注册表避免 Id 冲突）
        AgentRegistry.Clear();
        var loaded = Systems.ArchiveSystem.BuildAgentFromArchive(store, store.Load(archiveId)!, toolSourceAgent: agent);

        // 提示记录随对话历史保留
        var notices = GetBoundaryNotices(loaded);
        Assert.Equal(2, notices.Count);
        Assert.Contains("第 1 次进入", notices[0]);
        Assert.Contains("第 1 次退出", notices[1]);

        // 阶段状态恢复（Phase 0 日常维护），序号保留并继续递增
        var loadedPhase = loaded.GetModule<PhaseManagementModule>()!;
        Assert.Equal(0, loadedPhase.CurrentPhaseIndex);
        Assert.Equal("LppDailyRole", loaded.Role!.RoleId);

        var (success, error) = loadedPhase.TryEnterDevelopmentCycle();
        Assert.True(success, $"读档后再进入失败: {error}");
        Assert.Contains("第 2 次进入", GetBoundaryNotices(loaded)[2]);
    }

    [Fact]
    public void BoundaryNotices_VisibleToPhase0_NotVisibleToPhase4()
    {
        var agent = CreateLppAgent("LppDailyRole");
        var phaseMgmt = agent.GetModule<PhaseManagementModule>()!;

        // 完整循环：进入开发循环（注入入口）→ 模拟验收阶段 → 回归日常（注入出口）
        Assert.True(phaseMgmt.TryEnterDevelopmentCycle().success);
        SetPhaseIndex(phaseMgmt, 4);
        agent.Role!.SwitchRole("LppReviewRole");
        Assert.True(phaseMgmt.TryReturnToDaily().success);
        Assert.Equal(2, GetBoundaryNotices(agent).Count);

        // Phase 0（当前）上下文应含边界提示
        var phase0Messages = BuildContext(agent);
        Assert.Contains(phase0Messages, m => m.Fragments.Any(f => f.Content.Contains("开发循环边界")));

        // 切到 Phase 4：上下文不应含边界提示（归属 LppDailyRole 被共享可见性过滤）
        SetPhaseIndex(phaseMgmt, 4);
        agent.Role!.SwitchRole("LppReviewRole");
        var phase4Messages = BuildContext(agent);
        Assert.DoesNotContain(phase4Messages, m => m.Fragments.Any(f => f.Content.Contains("开发循环边界")));
    }

    // ═══════════════ helper ═══════════════

    private static List<string> GetBoundaryNotices(Agent agent)
    {
        return agent.Conversation!.Entries
            .OfType<ParseResultEntry>()
            .Where(e => e.AssistantRecord is { } ar
                && ar.OwnerRoleId == "LppDailyRole"
                && ar.Content.Contains("开发循环边界"))
            .Select(e => e.AssistantRecord!.Content)
            .ToList();
    }

    private static void SetPhaseIndex(PhaseManagementModule module, int index)
    {
        var field = typeof(PhaseManagementModule).GetField(
            "<CurrentPhaseIndex>k__BackingField",
            BindingFlags.NonPublic | BindingFlags.Instance);
        field!.SetValue(module, index);
    }

    private static void SetLoopCount(PhaseManagementModule module, int count)
    {
        var field = typeof(PhaseManagementModule).GetField(
            "<LoopCount>k__BackingField",
            BindingFlags.NonPublic | BindingFlags.Instance);
        field!.SetValue(module, count);
    }

    /// <summary>仿 ContextBuildSystem.Execute 的 Build 段：按优先度构建上下文容器。</summary>
    private static IReadOnlyList<Message> BuildContext(Agent agent)
    {
        var operations = new ContextOperationContainer();
        var buildContext = new BuildContext();
        var contributors = agent.ContextManager!.GetContributors()
            .Select(m => (Module: m, Priority: GetPriority(m)))
            .OrderBy(x => x.Priority)
            .Select(x => x.Module)
            .ToList();
        foreach (var contributor in contributors)
        {
            operations = contributor.Build(operations, buildContext);
        }

        return ContextContainerBuilder.Build(operations, buildContext).ToMessages();
    }

    private static int GetPriority(IContextContributor contributor)
    {
        var attr = contributor.GetType().GetCustomAttribute<ContextContributorAttribute>();
        return attr?.Priority ?? int.MaxValue;
    }
}
