namespace Orange.Ams.Systems;

/// <summary>
/// 项目规划者委托后端服务——继承 PhasedPlanningDelegationService，仅传递 PhaseManagementConfig，无额外逻辑。
/// </summary>
public sealed class ProjectPlannerDelegationService : PhasedPlanningDelegationService
{
    public ProjectPlannerDelegationService(
        Agent owner, string delegationId, string delegationTypeId,
        PhaseManagementConfig phaseConfig, DelegationRequest request)
        : base(owner, delegationId, delegationTypeId, phaseConfig, request) { }
}

/// <summary>
/// 测试项目规划者委托后端服务——继承 PhasedPlanningDelegationService，仅传递 PhaseManagementConfig，无额外逻辑。
/// </summary>
public sealed class TestProjectPlannerDelegationService : PhasedPlanningDelegationService
{
    public TestProjectPlannerDelegationService(
        Agent owner, string delegationId, string delegationTypeId,
        PhaseManagementConfig phaseConfig, DelegationRequest request)
        : base(owner, delegationId, delegationTypeId, phaseConfig, request) { }
}
