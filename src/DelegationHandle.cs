namespace Orange.Ams;

/// <summary>
/// 委托句柄——委托的运行时控制接口，委托本质的具象化。
/// 持返回汇报的 TaskCompletionSource（发起者 await 获取汇报）+ 中断/归档回调（发起者传达控制信号）+ DelegationId。
/// 流程归句柄管——句柄是控制权的具象化。
/// SetReport 由后端 System 调用（internal），发起者只能 await ReportTask。
/// 句柄独立于后端模块（经回调通讯），运行时对象不存档（读档重建）。
/// </summary>
public sealed class DelegationHandle
{
    private readonly TaskCompletionSource<Report> _reportTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Action? _onAbort;
    private readonly Action? _onArchive;

    /// <summary>委托唯一标识（Guid）。</summary>
    public string DelegationId { get; }

    /// <summary>发起者 await 此 Task 获取汇报结果。</summary>
    public Task<Report> ReportTask => _reportTcs.Task;

    /// <summary>
    /// 创建委托句柄。
    /// </summary>
    /// <param name="delegationId">委托唯一标识。</param>
    /// <param name="onAbort">中断回调（句柄 RequestAbort 触发，必选——不需要则传空实现）。</param>
    /// <param name="onArchive">归档回调（句柄 RequestArchive + 存档责任链触发，不需要归档的忽略实现）。</param>
    public DelegationHandle(string delegationId, Action? onAbort = null, Action? onArchive = null)
    {
        DelegationId = delegationId ?? throw new ArgumentNullException(nameof(delegationId));
        _onAbort = onAbort;
        _onArchive = onArchive;
    }

    /// <summary>请求中断委托（由发起者调用，触发 onAbort 回调）。</summary>
    public void RequestAbort()
    {
        _onAbort?.Invoke();
    }

    /// <summary>请求归档委托（由发起者/存档责任链调用，触发 onArchive 回调）。</summary>
    public void RequestArchive()
    {
        _onArchive?.Invoke();
    }

    /// <summary>由后端 System 调用，设置汇报结果并完成 TCS。internal 可见性——发起者不能直接调用。</summary>
    internal void SetReport(Report report)
    {
        ArgumentNullException.ThrowIfNull(report);
        _reportTcs.TrySetResult(report);
    }

    /// <summary>由后端 System 调用，设置异常并完成 TCS。</summary>
    internal void SetException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        _reportTcs.TrySetException(exception);
    }
}
