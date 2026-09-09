namespace Orange.Ams;

/// <summary>
/// 多阶段委托后端配置--PhasedPlanningBackend 的特有配置。
/// 持有 PhaseManagement（阶段管理配置，含 PhaseRoleIds + MaxLoopCount）。
/// 超时通过基类 BackendConfig.TimeoutSeconds 设置。
/// </summary>
public sealed class PhasedPlanningBackendConfig : BackendConfig
{
    /// <summary>阶段管理配置--各阶段 RoleId + 循环上限。阶段转换目标由各 RoleDefinition.AdvanceTargetRoleId 声明。</summary>
    public required PhaseManagementConfig PhaseManagement { get; init; }
}
