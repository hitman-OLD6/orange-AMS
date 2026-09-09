using Orange.Ams.Systems;

namespace Orange.Ams;

/// <summary>
/// 后端定义——框架级纯静态数据，描述一个委托后端类型。
/// 与 DelegationDefinition/RoleDefinition/ReportDefinition 并列。
/// 每个内置后端类型是一个 sealed 子类（如 SubAgentBackendDefinition）。
/// BackendDefinitionRegistry 静态类维护，框架初始化时预置 SubAgentBackend。
/// 两类后端：
///   - 模块类后端（InternalDelegationBackend/GrillBackend，保持模块形态，Q11）→ <see cref="CreateBackendModule"/>；
///   - 服务类后端（SubAgent/McpEnhanced/PhasedPlanning/ProjectPlanner/TestProjectPlanner，任务级服务）→ <see cref="CreateDelegationService"/>。
/// </summary>
public abstract class BackendDefinition
{
    /// <summary>后端类型唯一标识（如 "SubAgentBackend"）。</summary>
    public abstract string TypeId { get; }

    /// <summary>后端类型名称。</summary>
    public abstract string Name { get; }

    /// <summary>后端类型描述。</summary>
    public abstract string Description { get; }

    /// <summary>
    /// 工厂方法——创建该后端类型对应的 DelegationBackendModule 实例（模块类后端）。
    /// 服务类后端默认抛 NotSupportedException。
    /// </summary>
    public virtual DelegationBackendModule CreateBackendModule(
        Agent agent, string delegationId, string delegationTypeId, BackendConfig? config)
        => throw new NotSupportedException($"后端 '{TypeId}' 为服务类后端，不支持模块形态创建");

    /// <summary>
    /// 工厂方法——创建该后端类型对应的委托后端服务（服务类后端）。
    /// 模块类后端返回 null。
    /// </summary>
    public virtual IDelegationService? CreateDelegationService(
        Agent agent, string delegationId, string delegationTypeId, BackendConfig? config, DelegationRequest request)
        => null;
}

/// <summary>
/// 后端配置基类——DelegationDefinition.BackendConfig 返回的具体配置类型。
/// 子类（如 SubAgentBackendConfig）持有该后端类型的特有配置字段。
/// </summary>
public abstract class BackendConfig
{
    /// <summary>
    /// 委托后端超时秒数（null = 回落默认 1200s / 20 分钟）。
    /// 后端 System 在创建子 Agent 的 linkedCts 时读取此值并 CancelAfter。
    /// </summary>
    public int? TimeoutSeconds { get; init; }

    /// <summary>
    /// grill 模式下委托后端超时秒数（null = 按规则回落：优先 <see cref="TimeoutSeconds"/>，均 null 则默认超时 + 600s）。
    /// 仅在委托启用 grill 对齐流程时生效。
    /// </summary>
    public int? GrillTimeoutSeconds { get; init; }
}
