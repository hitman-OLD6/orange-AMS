namespace Orange.Ams;

/// <summary>
/// 多阶段委托后端定义--abstract 基类，描述通过工具触发 Role+工具集切换、按转换声明推进多阶段的后端。
/// 定义层只负责 config 解析（提取 PhaseManagementConfig），Module 创建交给子类。
/// </summary>
public abstract class PhasedPlanningBackendDefinition : BackendDefinition
{
    /// <summary>
    /// 工厂方法--子类返回具体 Module 实例。
    /// </summary>
    /// <param name="delegationId">委托标识。</param>
    /// <param name="delegationTypeId">委托类型标识。</param>
    /// <param name="phaseConfig">阶段管理配置。</param>
    public abstract DelegationBackendModule CreateModule(
        string delegationId, string delegationTypeId, PhaseManagementConfig phaseConfig);

    /// <summary>
    /// 从 BackendConfig 提取 PhasedPlanningBackendConfig，调用子类 CreateModule 创建 Module。
    /// </summary>
    public override DelegationBackendModule CreateBackendModule(
        Agent agent, string delegationId, string delegationTypeId, BackendConfig? config)
    {
        if (config is PhasedPlanningBackendConfig phasedConfig)
        {
            var module = CreateModule(delegationId, delegationTypeId, phasedConfig.PhaseManagement);
            return module;
        }

        throw new InvalidOperationException(
            $"委托类型 '{delegationTypeId}' 的 BackendConfig 为空或类型不匹配，需要 PhasedPlanningBackendConfig");
    }
}
