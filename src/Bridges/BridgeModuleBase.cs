namespace Orange.Ams.Bridges;

/// <summary>
/// 桥接模块抽象基类--第四类模块的专属基类，与 CoreModuleBase/FrameworkModuleBase 平行。
/// 承载桥接公开契约（Start/SubmitAndWaitAsync/WaitForCompletionAsync/RunAsync），
/// 供宿主（Playground Console / Avalonia UI / 其他）经统一多态接口驱动 agent 流程。
/// 桥接模块的公开操作是其本质契约，故放内核抽象而非 app 具象层（ADR 0029 + Q6 决策）。
/// </summary>
public abstract class BridgeModuleBase : ModuleBase
{
    /// <summary>
    /// 非阻塞启动核心流程 + 事件循环（后台任务），立即返回。
    /// 直接转发 ct（不包装内部 CTS）--ct 是 agent 流程内所有异步任务的统一中止标记。
    /// </summary>
    public abstract void Start(CancellationToken ct);

    /// <summary>
    /// 投递用户输入 + 等待一次完整流程结束（FlowIdleEvent）。
    /// 正常流程错误不抛异常（由桥接内部处理），ct 取消时抛 OperationCanceledException。
    /// </summary>
    public abstract Task SubmitAndWaitAsync(string input, CancellationToken ct);

    /// <summary>等待所有后台任务结束（核心流程 + 事件循环）。</summary>
    public abstract Task WaitForCompletionAsync(CancellationToken ct);

    /// <summary>便捷方法 = Start(ct) + await WaitForCompletionAsync(ct)。阻塞直到 ct 取消或 Channel 关闭。</summary>
    public abstract Task RunAsync(CancellationToken ct);

    /// <summary>
    /// 清理桥接资源（Q11/S8）：取消全局事件订阅 + Dispose 链接。
    /// 在 <see cref="OrangeApp.Shutdown"/> 中于 <see cref="Agent.Destroy"/> 之前调用，
    /// 避免旧桥接响应新 agent 的 Registry 事件导致重复 Emit + 内存泄漏。
    /// 默认空实现，具体桥接（如 AvaloniaBridgeModule）按需覆写。
    /// </summary>
    public virtual void Cleanup() { }
}
