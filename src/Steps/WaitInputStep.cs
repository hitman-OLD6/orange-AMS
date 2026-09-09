using Orange.Ams.Serialization;

namespace Orange.Ams.Steps;

/// <summary>
/// 挂起步骤--显式空闲态（需求 R4/R13，QI7a）。
/// WhenAny 等待多事件源：用户输入（门户注入）/ 静默重试（门户注入，不写对话历史）/
/// 活跃 agent 句柄完成（异步汇报，P4 实现）/ CT 取消（硬终止唤醒）。
/// 输入经 _pendingInput 缓冲（lock 保护）--补偿启动/挂起窗口时序：
/// "上轮返回~本轮挂起"窗口与"挂起中"到达的输入均不丢失，RunAsync 开头先消费暂存。
/// </summary>
public sealed class WaitInputStep : Step
{
    private readonly object _gate = new();

    /// <summary>暂存的用户输入（跨窗口缓冲，RunAsync 开头消费）。单槽：忙碌指示，已有暂存时拒绝新输入。</summary>
    private string? _pendingInput;

    /// <summary>本轮等待的用户输入 TCS：门户方法 SubmitUserInput 经 TryAcceptInput 注入。</summary>
    private TaskCompletionSource<string> _inputTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>本轮等待的静默重试 TCS：门户方法 RequestRetry 经 TryAcceptRetry 注入（不写对话历史）。</summary>
    private TaskCompletionSource _retryTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>本轮等待的子句柄汇报 TCS（推模式）：句柄汇报经 OnChildReport 唤醒（主 agent 空闲态发起新流程）。</summary>
    private TaskCompletionSource _reportTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public WaitInputStep(Agent owner) : base(owner) { }

    /// <summary>
    /// 门户转接入口：输入暂存 + 尝试唤醒挂起等待。返回 false = 拒绝（null 输入或已有未消费暂存）。
    /// </summary>
    public bool TryAcceptInput(string content)
    {
        if (content is null) return false;

        lock (_gate)
        {
            if (_pendingInput is not null)
                return false; // 已有未消费输入（忙碌指示）
            _pendingInput = content;
        }

        // 唤醒挂起的 WhenAny（无等待者/已完成时幂等失败，无害--数据已在暂存，下轮 RunAsync 开头消费）
        _inputTcs.TrySetResult(content);
        return true;
    }

    /// <summary>门户转接入口（静默重试）：set 重试 TCS 唤醒挂起，返回是否唤醒成功。</summary>
    public bool TryAcceptRetry() => _retryTcs.TrySetResult();

    public override async Task<StepResult> RunAsync(CancellationToken ct)
    {
        // 1. 先消费窗口期暂存的输入（挂起前到达，未丢失）
        string? content;
        lock (_gate)
        {
            content = _pendingInput;
            _pendingInput = null;
        }

        // 2. 无暂存则挂起等待（重建 TCS：旧 TCS 的窗口期 set 数据已进暂存，重建不丢数据）
        if (content is null)
        {
            // R14 阶段4补充（第一道）：忙碌态汇报到达续跑——挂起前检查汇报标志，true 则直接发起流程
            if (Owner.AgentFlow!.ChildReportArrived)
                return StepResult.Next(StepIds.BuildContext);

            // R18 阶段4补充：忙碌态静默重试暂存——回 WaitInput 时消费，不写对话历史
            if (Owner.AgentFlow!.ConsumePendingRetry())
                return StepResult.Next(StepIds.BuildContext);

            _inputTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _retryTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _reportTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            // R14 阶段4补充（double-check）：重建 TCS 后、WhenAny 前再查一次，
            // 覆盖「第一道检查后 ~ 重建 TCS 前」OnChildReport 到达 set 旧 _reportTcs 的跨线程窗口
            if (Owner.AgentFlow!.ChildReportArrived)
                return StepResult.Next(StepIds.BuildContext);

            // 推模式：子句柄汇报经 OnChildReport 唤醒 _reportTcs（替代旧拉模式 WhenAny 轮询活跃句柄 Completion）。
            var inputTask = _inputTcs.Task;
            var retryTask = _retryTcs.Task;
            var reportTask = _reportTcs.Task;
            var tasks = new List<Task> { inputTask, retryTask, reportTask };
            // CT 取消监听：确保 Destroy/中止能唤醒挂起步骤（传播 OCE 给执行者）
            tasks.Add(Task.Delay(Timeout.InfiniteTimeSpan, ct));

            var completed = await Task.WhenAny(tasks).ConfigureAwait(false);

            if (completed == inputTask)
            {
                lock (_gate)
                {
                    content = _pendingInput;
                    _pendingInput = null;
                }
            }
            else if (completed.IsCanceled)
            {
                // CT 取消（硬终止）--传播给执行者
                ct.ThrowIfCancellationRequested();
            }

            // retry / 子句柄汇报唤醒：content 保持 null（不写对话历史）
        }

        if (content is { } text)
            Owner.Conversation!.AddUserInput(text);

        // 静默重试 / 汇报唤醒 / 用户输入：均前往构建上下文
        return StepResult.Next(StepIds.BuildContext);
    }

    /// <inheritdoc />
    /// <remarks>暂停 = 直接替换（本身挂起态，无在途数据）；门户负责记录挂起区 + 步骤级 CTS 取消唤醒。</remarks>
    public override void Pause() { }

    /// <inheritdoc />
    /// <remarks>
    /// 停止（阶段 4 G1）= 唤醒挂起等待（静默重试通道唤醒 WhenAny；本身无在途活动，仅让执行者推进到停止处理）。
    /// 唤醒后 RunAsync 返回 Next(BuildContext)，执行者 StopPending 分支拦截停驻 WaitInput。
    /// </remarks>
    public override void Stop() => TryAcceptRetry();

    /// <inheritdoc />
    /// <remarks>挂起步骤无在途：唤醒即完成（同 Stop），不能用基类默认（等待挂起会死锁）。</remarks>
    public override Task PrestopAsync()
    {
        Stop();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    /// <remarks>
    /// 子句柄汇报到达（推模式）——空闲步骤判定是否主 agent：主 agent 发起新流程（唤醒挂起，转 BuildContext 处理汇报）；
    /// 子 agent 空闲态不发起（阻塞委托，汇报在 WaitHandlesStep 等待句柄时由 WhenAll 感知，无需唤醒）。
    /// </remarks>
    public override void OnChildReport()
    {
        if (Owner.IsMainAgent)
            _reportTcs.TrySetResult();
    }

    /// <inheritdoc />
    /// <remarks>归档 = 写 pendingInput 暂存（WaitInput 快照恢复入口回填）。</remarks>
    public override void Archive(ArchiveWriter writer)
    {
        lock (_gate)
        {
            if (_pendingInput is not null)
                writer.Write("pendingInput", _pendingInput);
        }
    }
}
