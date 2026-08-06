namespace Orange.Ams;

/// <summary>
/// 测试项目规划者后端模块--sealed，继承 PhasedPlanningBackendModule。
/// 仅传递 PhaseManagementConfig 到基类，无额外逻辑。
/// </summary>
public sealed class TestProjectPlannerBackendModule : PhasedPlanningBackendModule
{
    public TestProjectPlannerBackendModule(string delegationId, string delegationTypeId, PhaseManagementConfig phaseConfig)
        : base(delegationId, delegationTypeId, phaseConfig) { }

    internal TestProjectPlannerBackendModule() { }
}
