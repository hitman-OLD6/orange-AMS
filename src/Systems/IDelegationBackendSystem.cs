using Orange.Ams.Handles;

namespace Orange.Ams;

/// <summary>
/// 委托后端 System 公共契约——所有后端专属 System 必须实现此接口。
/// 定义后端 System 的生命周期方法：执行、中断、归档、唤醒、读档重建。
/// internal 可见性——外部不直接操作后端 System，通过 AgentHandle 交互。
/// </summary>
internal interface IDelegationBackendSystem : ISystem
{
    /// <summary>执行委托——后端 System 接管控制权、按序执行操作、完成后通过 handle.SetReport 归还控制权。</summary>
    Task ExecuteAsync(AgentHandle handle);

    /// <summary>中断委托（原句柄 ForceStop 触发，S6 迁移后经句柄 Stop/归档分流路径）。fire-and-forget 取消执行。</summary>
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
    Task ReactivateAsync(AgentHandle newHandle, string mode, string? content);

    /// <summary>
    /// 读档重建——从存档恢复后端状态 + 重建句柄 + 恢复执行。
    /// 由 AgentHandle.Restore()（子句柄分支）激活时调用（Q6:b 静态编排已删除）。
    /// </summary>
    /// <param name="handle">读档重建的委托句柄。</param>
    /// <param name="archiveMeta">句柄归档元数据（R4 可选）——携带步骤位置/待发用户输入，
    /// 用于激活信号分流（WaitInput+输入→投递原输入；WaitInput 无输入→不投递；其他→继续执行）。旧存档/旧调用为 null 时保持既有"继续执行"行为。</param>
    Task RestoreAsync(AgentHandle handle, AgentArchiveMetadata? archiveMeta = null);
}
