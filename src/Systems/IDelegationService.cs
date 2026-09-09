using Orange.Ams.Handles;

namespace Orange.Ams.Systems;

/// <summary>
/// 委托后端服务公共契约——所有"创建子 agent"的委托后端服务必须实现此接口。
/// 方法 = 原 <see cref="Orange.Ams.IDelegationBackendSystem"/> 5 个，语义不变。
/// 服务不再附着 agent 模块（弃 SystemBase/ISystem），由 [agent 任务](../../Handles/CONTEXT.md)（AT）持有、由句柄控制。
/// </summary>
public interface IDelegationService
{
    /// <summary>设置委托句柄（协调入口创建服务后注入）。</summary>
    void SetHandle(AgentHandle handle);

    /// <summary>执行委托——服务接管控制权、按序执行操作、完成后通过 handle.SetReport 归还控制权。</summary>
    Task ExecuteAsync(AgentHandle handle);

    /// <summary>中断委托——经句柄 Stop/Prestop 路径（fire-and-forget 取消执行）。</summary>
    void Abort();

    /// <summary>归档委托（句柄 RequestArchive + 存档责任链触发）。服务负责子资源归档。</summary>
    void Archive();

    /// <summary>
    /// 唤醒——读档重建子 Agent + 注入新委托内容（replace/inject） + 重新执行。
    /// </summary>
    /// <param name="newHandle">新委托句柄。</param>
    /// <param name="mode">唤醒模式（"replace" 或 "inject"）。</param>
    /// <param name="content">replace 模式为 delegationJson；inject 模式为 injectionJson。</param>
    Task ReactivateAsync(AgentHandle newHandle, string mode, string? content);

    /// <summary>
    /// 读档重建——从存档恢复执行状态 + 重建句柄 + 恢复执行。
    /// 由 AgentHandle.Restore()（子句柄分支）激活时调用。
    /// </summary>
    /// <param name="handle">读档重建的委托句柄。</param>
    /// <param name="archiveMeta">句柄归档元数据——携带步骤位置/待发用户输入，用于激活信号分流。</param>
    Task RestoreAsync(AgentHandle handle, AgentArchiveMetadata? archiveMeta = null);

    /// <summary>
    /// 提交中止汇报（I6-a，2026-08-18）——子 agent 被用户中止时生成「中止汇报」并经句柄 SetReport 提交。
    /// 默认空实现（服务类后端覆写）；Step.AbortAsync 经 Owner 委托后端调用。
    /// </summary>
    void SubmitAbortReport(string reason) { }
}
