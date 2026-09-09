namespace Orange.Ams;

/// <summary>
/// 委托生命周期事件（静态类，仿 AgentRegistry 事件模式）。
/// 内核负责触发，回调逻辑由宿主（如 UI 跟随模式）订阅注入。
/// 事件参数均为基础类型 Guid，避免将内核对象暴露给外部程序集。
/// </summary>
public static class DelegationEvents
{
    /// <summary>
    /// 子 agent 型委托发起后（子 agent 完全初始化）触发。
    /// 参数：父 agent Id + 子 agent Id。
    /// 覆盖 SubAgentBackend 与 PhasedPlanningBackend 两类后端；唤醒/读档恢复不触发（非"发起委托"）。
    /// </summary>
    public static event Action<Guid, Guid>? DelegationStarted;

    /// <summary>
    /// 子 agent 型委托提交汇报后触发（含失败汇报 / 唤醒后再次汇报）。
    /// 参数：父 agent Id + 汇报的子 agent Id。
    /// 内部委托（InternalDelegation）不触发（无子 agent）。
    /// </summary>
    public static event Action<Guid, Guid>? ReportSubmitted;

    /// <summary>触发 DelegationStarted（C# 事件仅限声明类内部 Invoke，供内核 System 调用）。</summary>
    internal static void RaiseDelegationStarted(Guid parentAgentId, Guid childAgentId)
        => DelegationStarted?.Invoke(parentAgentId, childAgentId);

    /// <summary>触发 ReportSubmitted（C# 事件仅限声明类内部 Invoke，供内核模块调用）。</summary>
    internal static void RaiseReportSubmitted(Guid parentAgentId, Guid childAgentId)
        => ReportSubmitted?.Invoke(parentAgentId, childAgentId);
}
