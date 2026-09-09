using System.Diagnostics;

using Orange.Ams.Serialization;

namespace Orange.Ams.Handles;

/// <summary>
/// 句柄基类（Handle）——异步执行的引用 + 流程控制和数据双向信息桥。
/// 两个职责：TCS 数据传递 + 生命周期。异步操作结束后句柄立即销毁，依赖方自行持有引用。
/// 基类持控制通道（TCS 数据通道 + ct 包装 + 生命周期状态），子类持业务元数据（句柄字段划分）。
/// 句柄直接持有 ct（Q9a）：初始化后持有实际 CTS/Token，句柄是流程内 ct 的唯一提供者。
/// 停止语义已上移步骤（六方法 Stop/Prestop 属步骤，非句柄）；句柄仅保留生命周期 + 归档转发入口。
/// Release 由销毁路径内部自动调用（释放资源并销毁句柄）。
/// 阶段6（2026-08-21）：句柄去时间化——超时逻辑（含计时）已上移核心流程，句柄不再持超时计时，
/// 退化为纯结果传递通道（TCS 传汇报/工具结果）+ ct 包装（仅传取消，不传时间）。
/// </summary>
public abstract class Handle
{
    /// <summary>句柄唯一标识（tool 句柄 = ToolCallId；agent 句柄 = DelegationId 等）。</summary>
    public string HandleId { get; }

    /// <summary>生命周期状态（句柄状态）。</summary>
    public HandleState State { get; protected set; } = HandleState.Uninitialized;

    /// <summary>
    /// ct 包装：句柄直接持有的实际 CTS/Token（Q9a）。
    /// 初始化后持有实际 CTS 而非仅配置引用；取消路径统一经句柄控制。
    /// </summary>
    public CancellationTokenSource? CancellationSource { get; protected set; }

    /// <summary>句柄承载的取消令牌（ct 包装）。初始化后可用。</summary>
    public CancellationToken CancellationToken => CancellationSource?.Token ?? default;

    /// <summary>
    /// 结果呈现通道（TCS 独立承载）——句柄销毁后 TCS 仍独立存活承载结果。
    /// 子类暴露具体类型（Task&lt;ToolResult&gt; / Task&lt;Report&gt;），此处以 Task 统一呈现。
    /// </summary>
    public abstract Task Completion { get; }

    /// <summary>注册我的句柄中心 AT（internal，申请即注册时注入）。用于自注销（句柄销毁时反查父并从句柄树字典移除）。</summary>
    internal AgentTask? Manager { get; set; }

    /// <summary>
    /// 句柄指向的子 Agent（agent 句柄覆写；tool 句柄 null）。
    /// 供句柄树快照按 TargetAgentId 递归展开子管理器，并支持多父检测。
    /// </summary>
    public virtual Guid? TargetAgentId => null;

    /// <summary>时间戳：句柄创建时刻（诊断/树快照展示用）。</summary>
    public DateTime CreatedAt { get; } = DateTime.UtcNow;

    /// <summary>构造句柄。</summary>
    /// <param name="handleId">句柄唯一标识，不能为空。</param>
    protected Handle(string handleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(handleId);
        HandleId = handleId;
    }

    // ═══════════════════════════════════════════
    //  生命周期虚方法（Q7a/Q8/Q11 双层初始化）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 初始化（双层初始化阶段 2：流程激活）——链接 ct，状态→初始化完成。
    /// 基类默认实现：若 CancellationSource 未建立则创建（链接父 ct）。不注入超时（阶段6 去时间化）。
    /// </summary>
    public virtual void Initialize(CancellationToken parentToken = default)
    {
        EnsureState(HandleState.Uninitialized, "初始化");
        CancellationSource ??= CancellationTokenSource.CreateLinkedTokenSource(parentToken);
        State = HandleState.Initialized;
    }

    /// <summary>启动流程——由宿主在 Initialize 后调用，状态→运行中。</summary>
    public virtual void OnStart()
    {
        EnsureState(HandleState.Initialized, "OnStart");
        State = HandleState.Running;
    }

    // ═══════════════════════════════════════════
    //  归档转发入口（供[归档调用链]调用）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 归档转发入口（供[归档调用链]调用）——内部转流程归档入口（AgentFlowModule.ArchiveCurrentStep）。
    /// agent 句柄覆写转 TargetAgent 的流程归档入口；tool 句柄无流程归档（基类空实现）。
    /// </summary>
    public virtual void Archive(ArchiveWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
    }

    /// <summary>释放钩子（原 OnRelease 私有化改名，Q5）。protected 供子类覆写释放业务资源，仅销毁路径内部调用。</summary>
    protected virtual void ReleaseInternal()
    {
    }

    // ═══════════════════════════════════════════
    //  状态机辅助
    // ═══════════════════════════════════════════

    /// <summary>断言当前状态等于期望值，否则抛 InvalidOperationException（fail-fast）。</summary>
    protected void EnsureState(HandleState expected, string operation)
    {
        if (State != expected)
            throw new InvalidOperationException(
                $"句柄 '{HandleId}' 当前状态为 {State}，无法执行 {operation}（期望 {expected}）");
    }

    /// <summary>断言当前状态在允许集合内，否则抛 InvalidOperationException（fail-fast）。</summary>
    protected void EnsureStateIn(IReadOnlyCollection<HandleState> allowed, string operation)
    {
        if (!allowed.Contains(State))
            throw new InvalidOperationException(
                $"句柄 '{HandleId}' 当前状态为 {State}，无法执行 {operation}（允许 {string.Join("/", allowed)}）");
    }

    /// <summary>
    /// 挂起——agent 空闲态（QB6-a：FlowIdle 等待驱动 / 委托等待汇报 / 读档待唤醒）。
    /// 仅 Running→Suspended 合法；tool 句柄无 Suspended 场景，不调用。
    /// </summary>
    public virtual void Suspend()
    {
        EnsureState(HandleState.Running, "挂起");
        State = HandleState.Suspended;
    }

    /// <summary>恢复——信号到达回到运行。仅 Suspended→Running 合法。</summary>
    public virtual void Resume()
    {
        EnsureState(HandleState.Suspended, "恢复");
        State = HandleState.Running;
    }

    // ═══════════════════════════════════════════
    //  句柄销毁
    // ═══════════════════════════════════════════

    /// <summary>句柄销毁——从管理器注销 + 释放 ct 包装（TCS 独立承载，结果不受影响）。幂等。</summary>
    internal void DisposeInternal()
    {
        // 自注销：句柄销毁时反查父并从句柄树字典移除（Manager 为 AT 引用，RemoveHandle 内部走句柄树字典 Remove）。
        Manager?.RemoveHandle(this);
        Manager = null;
        CancellationSource?.Dispose();
        CancellationSource = null;
    }
}
