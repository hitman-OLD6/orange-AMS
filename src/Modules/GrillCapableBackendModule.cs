namespace Orange.Ams;

/// <summary>
/// 允许使用 grill 模式的委托后端基类（中间基类，继承 DelegationBackendModule）。
/// SubAgentBackend 等业务委托后端继承此类，在 grill 模式启用时走对齐流程。
/// 防止 GrillBackend 等不应触发 grill 的后端误触发 grill 模式导致嵌套死锁。
/// 持有超时保护相关的运行时字段（IsInGracePeriod / ConfiscationTimer / GracePeriodTimer），
/// 供 SubAgentBackendSystem 和 PhasedPlanningBackendSystem 共享。
/// </summary>
public abstract class GrillCapableBackendModule : DelegationBackendModule
{
    /// <summary>
    /// 当前子 Agent 的 Id（默认空）。由 SubAgentBackendModule / PhasedPlanningBackendModule 覆写返回 ChildAgentId。
    /// 基类 DelegationBackendModule 通过此方法识别子 agent 型委托（用于汇报事件触发）。
    /// </summary>
    public virtual Guid ResolveChildAgentId() => Guid.Empty;

    /// <summary>此后端支持 grill 模式。</summary>
    public override bool CanUseGrill => true;

    /// <summary>
    /// 是否处于宽限期（超时保护激活后、grace period 到期前）。
    /// DelegationFlowMonitor 检查此标志：true 时只 nag 不 cancel。
    /// 运行时瞬态，不持久化。
    /// </summary>
    internal bool IsInGracePeriod { get; set; }

    /// <summary>
    /// 超时没收触发 Timer（替代原 LinkedCts.CancelAfter）。
    /// 到期时激活 ReportExtractionModule + 设 IsInGracePeriod + 启动 GracePeriodTimer。
    /// 运行时对象，不持久化。
    /// </summary>
    internal Timer? ConfiscationTimer { get; set; }

    /// <summary>
    /// 宽限期硬 Timer（5 分钟）。到期时构造超时汇报 + Cancel LinkedCts。
    /// 运行时对象，不持久化。
    /// </summary>
    internal Timer? GracePeriodTimer { get; set; }

    protected GrillCapableBackendModule(string delegationId, string delegationTypeId, string? layerId = null)
        : base(delegationId, delegationTypeId, layerId) { }

    /// <summary>读档用无参构造。</summary>
    protected GrillCapableBackendModule() { }

    protected internal override void OnDestroy()
    {
        base.OnDestroy();
        ConfiscationTimer?.Dispose();
        GracePeriodTimer?.Dispose();
    }
}
