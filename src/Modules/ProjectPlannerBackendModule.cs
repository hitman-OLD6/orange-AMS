namespace Orange.Ams;

/// <summary>
/// 项目规划者后端模块--sealed，继承 PhasedPlanningBackendModule。
/// 仅传递 PhaseManagementConfig 到基类，无额外逻辑。
/// </summary>
public sealed class ProjectPlannerBackendModule : PhasedPlanningBackendModule
{
    public ProjectPlannerBackendModule(string delegationId, string delegationTypeId, PhaseManagementConfig phaseConfig)
        : base(delegationId, delegationTypeId, phaseConfig) { }

    internal ProjectPlannerBackendModule() { }
}
