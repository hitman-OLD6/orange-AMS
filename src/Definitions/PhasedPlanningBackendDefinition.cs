using Orange.Ams.Systems;

namespace Orange.Ams;

/// <summary>
/// 多阶段委托后端定义--abstract 基类，描述通过工具触发 Role+工具集切换、按转换声明推进多阶段的后端。
/// 定义层只负责 config 解析（提取 PhaseManagementConfig），服务创建交给子类。
/// </summary>
public abstract class PhasedPlanningBackendDefinition : BackendDefinition
{
    /// <summary>
    /// 工厂方法--子类返回具体服务实例。
    /// </summary>
    public abstract IDelegationService CreateService(
        Agent agent, string delegationId, string delegationTypeId, PhaseManagementConfig phaseConfig, DelegationRequest request);

    /// <summary>
    /// 从 BackendConfig 提取 PhasedPlanningBackendConfig，调用子类 CreateService 创建服务。
    /// </summary>
    public override IDelegationService? CreateDelegationService(
        Agent agent, string delegationId, string delegationTypeId, BackendConfig? config, DelegationRequest request)
    {
        if (config is PhasedPlanningBackendConfig phasedConfig)
        {
            return CreateService(agent, delegationId, delegationTypeId, phasedConfig.PhaseManagement, request);
        }

        throw new InvalidOperationException(
            $"委托类型 '{delegationTypeId}' 的 BackendConfig 为空或类型不匹配，需要 PhasedPlanningBackendConfig");
    }
}
