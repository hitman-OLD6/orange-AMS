namespace Orange.Ams;

/// <summary>
/// 不允许使用 grill 模式的委托后端基类（中间基类，继承 DelegationBackendModule）。
/// GrillBackend 自身继承此类（防 grill 嵌套死锁），InternalDelegationBackend 同理
/// （内部委托是同 agent 内 Role 切换，grill 对齐流程不适用）。
/// </summary>
public abstract class GrillDisabledBackendModule : DelegationBackendModule
{
    /// <summary>此后端不支持 grill 模式（显式覆写，语义明确）。</summary>
    public override bool CanUseGrill => false;

    protected GrillDisabledBackendModule(string delegationId, string delegationTypeId, string? layerId = null)
        : base(delegationId, delegationTypeId, layerId) { }

    /// <summary>读档用无参构造。</summary>
    protected GrillDisabledBackendModule() { }
}
