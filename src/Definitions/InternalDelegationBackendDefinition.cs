namespace Orange.Ams;

/// <summary>
/// 内部委托后端定义--同一 agent 内切换 role 执行委托的后端框架级定义。
/// 不创建子 Agent，通过 RoleSwitchSignal 在同一 Agent 内切换 Role。
/// 单例模式，BackendDefinitionRegistry 静态构造函数自动注册。
/// </summary>
public sealed class InternalDelegationBackendDefinition : BackendDefinition
{
    public static InternalDelegationBackendDefinition Instance { get; } = new();
    private InternalDelegationBackendDefinition() { }

    public override string TypeId => "InternalDelegationBackend";
    public override string Name => "内部委托后端";
    public override string Description => "同一 agent 内切换 role 执行委托，不创建子 agent";

    /// <summary>
    /// 工厂方法--创建 InternalDelegationBackendModule 实例。
    /// 从 BackendConfig 提取 InternalDelegationBackendConfig 的 TargetRoleId。
    /// </summary>
    public override DelegationBackendModule CreateBackendModule(
        Agent agent, string delegationId, string delegationTypeId, BackendConfig? config)
    {
        if (config is not InternalDelegationBackendConfig internalConfig)
            throw new InvalidOperationException(
                $"委托类型 '{delegationTypeId}' 的 BackendConfig 为空或类型不匹配，无法确定内部委托目标 RoleId");

        return new InternalDelegationBackendModule(delegationId, delegationTypeId, internalConfig.TargetRoleId);
    }
}
