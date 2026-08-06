namespace Orange.Ams;

/// <summary>
/// 委托后端 System 公共契约——所有后端专属 System 必须实现此接口。
/// 定义后端 System 的生命周期方法：执行、中断、归档、唤醒、读档重建。
/// internal 可见性——外部不直接操作后端 System，通过 DelegationHandle 交互。
/// </summary>
internal interface IDelegationBackendSystem : ISystem
{
    /// <summary>执行委托——后端 System 接管控制权、按序执行操作、完成后通过 handle.SetReport 归还控制权。</summary>
    Task ExecuteAsync(DelegationHandle handle);

    /// <summary>中断委托（句柄 RequestAbort 触发）。fire-and-forget 取消执行。</summary>
    void Abort();

    /// <summary>归档委托（句柄 RequestArchive + 存档责任链触发）。后端 System 负责子资源归档。</summary>
    void Archive();

    /// <summary>
    /// 唤醒——读档重建子 Agent + 注入新委托内容（replace/inject） + 重新执行。
    /// 复用原 DelegationBackendModule（重置汇报字段，创建新句柄）。
    /// </summary>
    /// <param name="newHandle">新委托句柄。</param>
    /// <param name="mode">唤醒模式（"replace" 或 "inject"）。</param>
    /// <param name="content">replace 模式为 delegationJson；inject 模式为 injectionJson。</param>
    Task ReactivateAsync(DelegationHandle newHandle, string mode, string? content);

    /// <summary>
    /// 读档重建——从存档恢复后端状态 + 重建句柄 + 恢复执行。
    /// 由 ArchiveSystem.RestoreFlowState 在遍历 DelegationBackendModule 时调用。
    /// </summary>
    Task RestoreAsync(DelegationHandle handle);
}
