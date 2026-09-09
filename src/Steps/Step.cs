using Orange.Ams;
using Orange.Ams.Handles;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;

namespace Orange.Ams.Steps;

/// <summary>
/// 步骤契约--自包含流程单位的方法集。
/// 见 src/Systems/CONTEXT.md「步骤」（需求 R1，grill/步骤机模型）。
/// </summary>
public interface IStep
{
    /// <summary>agent 级一次性初始化（依赖准备），每次流程不重复执行。</summary>
    void GlobalInitialize();

    /// <summary>配置合法性检测（步骤自身配置合法性，一次性）。运行期前置检测不在此（归执行者）。</summary>
    void Validate();

    /// <summary>开始流程，返回 <see cref="StepResult"/> 表达下一步。</summary>
    /// <param name="ct">流程级取消令牌。</param>
    Task<StepResult> RunAsync(CancellationToken ct);

    /// <summary>中断流程（异步，允许等待子任务退出/异步清理）。</summary>
    Task InterruptAsync();

    /// <summary>停止（同步，有损失）：抛弃当前步骤进度，未完成句柄元数据入自动激活列表。</summary>
    void Stop();

    /// <summary>预停止（异步，无损失）：完成当前步骤后再停止。默认实现 = 调 Stop 后返回已完成任务。</summary>
    Task PrestopAsync();

    /// <summary>暂停（同步）：步骤级差异化挂起（各步骤自行重载，Q7-a）。</summary>
    void Pause();

    /// <summary>恢复（同步）：仅 PausedStep 重载，恢复执行。</summary>
    void Resume();

    /// <summary>归档（无返回）：写本步骤的归档片段（普通虚方法，无权限校验）。</summary>
    void Archive(ArchiveWriter writer);

    /// <summary>中止（异步）：停下当前步骤 + 触发中止汇报 + 进入空闲步骤，默认返回 Next(WaitInput)。</summary>
    Task<StepResult> AbortAsync();

    /// <summary>
    /// 子句柄汇报到达（推模式通知）——句柄汇报后父 agent 流程模块显式转接，各步骤按需重载：
    /// 默认空实现（主 agent 非空闲态汇报不显式挂钩流程）；仅 WaitInputStep（主 agent 空闲态发起新流程）
    /// / WaitHandlesStep（子 agent 等待句柄时）重载。
    /// </summary>
    void OnChildReport();
}

/// <summary>
/// 步骤抽象基类--提供 Owner 绑定与默认空实现（<see cref="GlobalInitialize"/>/<see cref="Validate"/>/<see cref="InterruptAsync"/>），
/// 强制子类实现 <see cref="RunAsync"/>。状态数据经 <see cref="Owner"/> 访问共享模块
/// （Conversation/ToolRegistry/Config/Role 等），不新增独立流程状态对象。
/// </summary>
public abstract class Step : IStep
{
    /// <summary>所属 Agent（构造绑定，经此访问共享状态模块）。</summary>
    protected Agent Owner { get; }

    /// <param name="owner">所属 Agent，不得为 null。</param>
    protected Step(Agent owner)
        => Owner = owner ?? throw new ArgumentNullException(nameof(owner));

    /// <summary>最近一次 <see cref="RunAsync"/> 任务（执行者调用时经 <see cref="CaptureRun"/> 记录，prestop 等待自然完成用）。</summary>
    private Task<StepResult>? _runTask;

    /// <summary>捕获当前 RunAsync 任务（执行者在调用 RunAsync 后记录；同一实例重跑时覆盖为最新任务）。</summary>
    internal void CaptureRun(Task<StepResult> task)
        => _runTask = task ?? throw new ArgumentNullException(nameof(task));

    /// <inheritdoc />
    public virtual void GlobalInitialize() { }

    /// <inheritdoc />
    public virtual void Validate() { }

    /// <inheritdoc />
    public abstract Task<StepResult> RunAsync(CancellationToken ct);

    /// <inheritdoc />
    public virtual Task InterruptAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public virtual void Stop() { }

    /// <inheritdoc />
    /// <remarks>
    /// 默认实现（阶段 4 裁定，2026-08-18）：先 await 本步骤流程自然完成（无损失），再调 <see cref="Stop"/>（此时无损失）。
    /// 「完成当前步骤」由步骤自身 RunAsync 承载；挂起步骤（WaitInput/Paused）覆写为唤醒（无在途活动，等待挂起会死锁）。
    /// </remarks>
    public virtual async Task PrestopAsync()
    {
        if (_runTask is { IsCompleted: false } task)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch
            {
                // 步骤异常已由执行者 catch 分支处理，prestop 仅等待收敛
            }
        }
        Stop();
    }

    /// <inheritdoc />
    public virtual void Pause() { }

    /// <inheritdoc />
    public virtual void Resume() { }

    /// <inheritdoc />
    public virtual void Archive(ArchiveWriter writer) { }

    /// <inheritdoc />
    /// <remarks>中止默认实现（S6）：停下当前步骤 + 经 Owner 委托后端提交中止汇报（仅子 agent 有后端；主 agent 不支持 abort，Q18）+ 转 WaitInput。</remarks>
    public virtual Task<StepResult> AbortAsync()
    {
        Stop();
        if (Owner.MainHandle is AgentHandle { BackendSystem: not null } handle)
            handle.BackendSystem!.SubmitAbortReport("用户中止");
        return Task.FromResult(StepResult.Next(StepIds.WaitInput));
    }

    /// <inheritdoc />
    /// <remarks>默认空实现：主 agent 非空闲态汇报不显式挂钩流程（走模块贡献注入下一轮上下文）。</remarks>
    public virtual void OnChildReport() { }
}
