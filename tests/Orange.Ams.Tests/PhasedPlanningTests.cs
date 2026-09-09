namespace Orange.Ams.Tests;

using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Definitions;
using Orange.Ams.Modules;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;
using Xunit;

/// <summary>
/// 阶段管理模块单元测试。
/// 注意：TryAdvance/TryTransitionTo 依赖 Owner.Role.RoleDefinition.AdvanceTargetRoleId，
/// 无法在无 Agent 的纯单元测试中测试，由集成测试覆盖。
/// </summary>
public class PhaseManagementModuleTests
{
    private static PhaseManagementConfig LinearConfig(int phaseCount)
    {
        var roleIds = Enumerable.Range(0, phaseCount).Select(i => $"Role{i}").ToArray();
        return new PhaseManagementConfig
        {
            PhaseRoleIds = roleIds,
            MaxLoopCount = null
        };
    }

    [Fact]
    public void Constructor_InitializesState()
    {
        var config = LinearConfig(3);
        var module = new PhaseManagementModule(config);

        Assert.Equal(0, module.CurrentPhaseIndex);
        Assert.Equal(3, module.PhaseRoleIds.Length);
        Assert.Equal(0, module.LoopCount);
        Assert.Null(module.MaxLoopCount);
    }

    [Fact]
    public void TryAdvance_NoOwner_ReturnsError()
    {
        // 无 Owner -> 无法读取 RoleDefinition.AdvanceTargetRoleId -> 返回错误
        var config = LinearConfig(3);
        var module = new PhaseManagementModule(config);

        var (success, error) = module.TryAdvance();

        Assert.False(success);
        Assert.NotNull(error);
    }

    [Fact]
    public void PhaseManagement_静态化_不再贡献工具可见性()
    {
        // ADR 0041：phased-planning 包由 Role 白名单静态提供，模块不再实现 IToolVisibilityContributor
        var config = LinearConfig(3);
        var module = new PhaseManagementModule(config);

        Assert.IsNotType<Orange.Ams.Tools.IToolVisibilityContributor>(module, exactMatch: false);
    }

    [Fact]
    public void ResetToInitialPhase_ResetsIndexAndLoop()
    {
        var config = LinearConfig(3);
        var module = new PhaseManagementModule(config);

        SetPrivateField(module, "<CurrentPhaseIndex>k__BackingField", 2);
        SetPrivateField(module, "<LoopCount>k__BackingField", 3);

        module.ResetToInitialPhase();

        Assert.Equal(0, module.CurrentPhaseIndex);
        Assert.Equal(0, module.LoopCount);
    }

    [Fact]
    public void ExitPhaseIndex_SetFromConfig()
    {
        var config = new PhaseManagementConfig
        {
            PhaseRoleIds = ["P1", "P2", "P3"],
            MaxLoopCount = 5,
            ExitPhaseIndex = 2
        };
        var module = new PhaseManagementModule(config);

        Assert.NotNull(module.ExitPhaseIndex);
        Assert.Equal(2, module.ExitPhaseIndex!.Value);
    }

    [Fact]
    public void NotifyUserInput_InExitPhase_ResetsLoopCount()
    {
        var config = new PhaseManagementConfig
        {
            PhaseRoleIds = ["P1", "P2", "P3", "P4", "P5"],
            MaxLoopCount = 5,
            ExitPhaseIndex = 3
        };
        var module = new PhaseManagementModule(config);

        SetPrivateField(module, "<CurrentPhaseIndex>k__BackingField", 3);
        SetPrivateField(module, "<LoopCount>k__BackingField", 2);

        module.NotifyUserInput();

        Assert.Equal(0, module.LoopCount);
        Assert.Equal(3, module.CurrentPhaseIndex);
    }

    [Fact]
    public void NotifyUserInput_NotInExitPhase_DoesNotReset()
    {
        var config = new PhaseManagementConfig
        {
            PhaseRoleIds = ["P1", "P2", "P3", "P4", "P5"],
            MaxLoopCount = 5,
            ExitPhaseIndex = 3
        };
        var module = new PhaseManagementModule(config);

        SetPrivateField(module, "<CurrentPhaseIndex>k__BackingField", 0);
        SetPrivateField(module, "<LoopCount>k__BackingField", 2);

        module.NotifyUserInput();

        Assert.Equal(2, module.LoopCount);
    }

    [Fact]
    public void NotifyUserInput_NoExitPhase_DoesNotReset()
    {
        var config = LinearConfig(3);
        var module = new PhaseManagementModule(config);

        SetPrivateField(module, "<LoopCount>k__BackingField", 2);

        module.NotifyUserInput();

        Assert.Equal(2, module.LoopCount);
    }

    [Fact]
    public void LppRoles_AdvanceTargetRoleId_Correct()
    {
        Assert.Equal("LppPlanningRole", LppInfoRole.Definition.AdvanceTargetRoleId);
        Assert.Equal("LppExecutionRole", LppPlanningRole.Definition.AdvanceTargetRoleId);
        Assert.Equal("LppReviewRole", LppExecutionRole.Definition.AdvanceTargetRoleId);
        Assert.Equal("LppAftermathRole", LppReviewRole.Definition.AdvanceTargetRoleId);
        Assert.Equal("LppInfoRole", LppAftermathRole.Definition.AdvanceTargetRoleId);
    }

    [Fact]
    public void PlannerRoles_AdvanceTargetRoleId_Correct()
    {
        Assert.Equal("PlannerExecutionRole", PlannerPlanningRole.Definition.AdvanceTargetRoleId);
        Assert.Equal("PlannerVerificationRole", PlannerExecutionRole.Definition.AdvanceTargetRoleId);
        Assert.Null(PlannerVerificationRole.Definition.AdvanceTargetRoleId); // 终态，用 SubmitReport
    }

    [Fact]
    public void DefaultRoleDefinition_AdvanceTargetRoleId_Null()
    {
        // AdapterRole 等非阶段 Role 默认无 AdvanceTargetRoleId
        Assert.Null(AdapterRole.Definition.AdvanceTargetRoleId);
    }

    private static void SetPrivateField(object obj, string fieldName, object value)
    {
        var field = typeof(PhaseManagementModule).GetField(fieldName,
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        field!.SetValue(obj, value);
    }

}

/// <summary>
/// 计划文档模块单元测试。
/// </summary>
public class PlanDocumentModuleTests
{
    [Fact]
    public void SetPlan_StoresText()
    {
        var module = new PlanDocumentModule();
        module.SetPlan("# 计划\n- 任务1\n- 任务2");

        Assert.Equal("# 计划\n- 任务1\n- 任务2", module.GetPlan());
    }

    [Fact]
    public void SetPlan_Null_BecomesEmpty()
    {
        var module = new PlanDocumentModule();
        module.SetPlan(null!);

        Assert.Equal(string.Empty, module.GetPlan());
    }

    [Fact]
    public void GetPlan_EmptyByDefault()
    {
        var module = new PlanDocumentModule();

        Assert.Equal(string.Empty, module.GetPlan());
    }
}

/// <summary>
/// 委托类型定义单元测试。
/// </summary>
public class DelegationDefinitionTests
{
    [Fact]
    public void ProjectPlanningDelegation_Definition()
    {
        var def = ProjectPlanningDelegation.Definition;

        Assert.Equal("ProjectPlanning", def.TypeId);
        Assert.Equal(DelegationCategory.Delivery, def.DelegationCategory);
        Assert.Equal(typeof(ProjectPlanningForm), def.FormType);
        Assert.Equal("ProjectPlannerBackend", def.BackendDefinitionId);
        Assert.Contains("ProjectCompletionReport", def.ReportDefinitionIds);
    }

    [Fact]
    public void ProjectPlanningDelegation_BackendConfig_HasPhaseManagement()
    {
        var def = ProjectPlanningDelegation.Definition;
        var config = BackendConfigResolver.Resolve(def.BackendDefinitionId, def.BackendConfigJson) as PhasedPlanningBackendConfig;

        Assert.NotNull(config);
        Assert.NotNull(config!.PhaseManagement);
        Assert.Equal(3, config.PhaseManagement.PhaseRoleIds.Length);
        Assert.Contains("PlannerPlanningRole", config.PhaseManagement.PhaseRoleIds);
        Assert.Contains("PlannerExecutionRole", config.PhaseManagement.PhaseRoleIds);
        Assert.Contains("PlannerVerificationRole", config.PhaseManagement.PhaseRoleIds);
        // 阶段转换目标由各 RoleDefinition.AdvanceTargetRoleId 声明，不再使用 OutTransitions
        Assert.Null(config.PhaseManagement.MaxLoopCount);
    }

    [Fact]
    public void ProjectCompletionReport_Definition()
    {
        var def = ProjectCompletionReportDefinition.Definition;

        Assert.Equal("ProjectCompletionReport", def.TypeId);
        Assert.Equal(typeof(ProjectCompletionReportForm), def.FormType);
    }
}
