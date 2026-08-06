namespace Orange.Ams;

/// <summary>
/// Grill 后端定义--grill 模式委托后端的框架级定义。
/// TypeId="GrillBackend"，与 SubAgentBackend/InternalDelegationBackend 并列。
/// 单例模式，BackendDefinitionRegistry 静态构造函数自动注册。
/// </summary>
public sealed class GrillBackendDefinition : BackendDefinition
{
    public static GrillBackendDefinition Instance { get; } = new();
    private GrillBackendDefinition() { }

    public override string TypeId => "GrillBackend";
    public override string Name => "Grill 委托后端";
    public override string Description => "grill 模式委托后端--创建临时父编排对齐阶段轮流提问/回答。";

    /// <summary>
    /// 工厂方法--创建 GrillBackendModule 实例。
    /// GrillBackend 不需要 BackendConfig（配置从子 agent 的 GrillDelegationModule 获取）。
    /// </summary>
    public override DelegationBackendModule CreateBackendModule(
        Agent agent, string delegationId, string delegationTypeId, BackendConfig? config)
    {
        return new GrillBackendModule(delegationId, delegationTypeId);
    }
}
