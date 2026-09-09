namespace Orange.Ams.Systems;

using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Steps;

/// <summary>
/// 步骤执行者--有状态无逻辑的流程推进机制（步骤机模型，QI2a 裁定原地重写，保留类型名与构造签名）。
/// 维护步骤配置表（id->步骤）+ 当前步骤引用，按 StepResult.NextStepId 推进流程。
/// 逻辑在步骤，执行者只做编排与状态持有（见 src/Systems/CONTEXT.md「步骤执行者」）。
/// 一次 RunAsync 阻塞到 Destroy（QI7a）：空闲态 = 当前步骤停在 WaitInputStep 挂起。
/// FlowIdleEvent 由执行者在"推进目标为 WaitInput/Terminated"时投递（QI7a）。
/// </summary>
#pragma warning disable CS9113 // QI2a：保留构造签名（强类型 System 引用）；步骤机下步骤经 Owner 访问模块 System，这些参数 P2 暂不读取，P6 信号清理阶段移除。
public sealed class RunFlowSystem(
    AgentFlowModule host,
    Agent owner,
    ContextBuildSystem contextBuild,
    AiServiceSelectionSystem selection,
    ApiRequestSystem request,
    ReplyParseSystem replyParse,
    RoleSwitchSystem roleSwitch) : SystemBase(host, owner)
{
#pragma warning restore CS9113
    private IStep? _currentStep;
    private readonly Dictionary<string, IStep> _steps = new();

    /// <summary>步骤级 CTS（链接流程级）——暂停门户经 <see cref="CancelStep"/> 单独取消当前步骤 await（I5-a）。</summary>
    private CancellationTokenSource? _stepCts;

    /// <summary>错误重试计数（阶段6，QI36b=a：DelegationFlowMonitor 错误退避重试收编）。成功推进一步即复位。</summary>
    private int _errorRetryCount;

    private const int MaxErrorRetries = 3;

    /// <summary>当前步骤（供门户方法/步骤判定查询）。</summary>
    internal IStep? CurrentStep => _currentStep;

    /// <summary>是否空闲（当前步骤为 null 或 WaitInputStep 挂起）。供 GrillBackendSystem 等查询（QI10c=a）。</summary>
    internal bool IsFlowIdle => _currentStep is null or WaitInputStep;

    /// <summary>注册步骤配置（CreateSystems 时由 AgentFlowModule 调用）。</summary>
    internal void RegisterStep(string id, IStep step) => _steps[id] = step;

    /// <summary>注入初始步骤（读档恢复编排在 RunAsync 前调用，I8-a）。WaitInput 时冲洗启动窗口暂存。</summary>
    internal void SetInitialStep(string stepId)
    {
        _currentStep = Resolve(stepId);
        if (_currentStep is WaitInputStep)
            host.FlushPendingInputs();
    }

    /// <summary>注入初始步骤对象（PausedStep 动态实例用，非注册步骤）。</summary>
    internal void SetInitialStep(IStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        _currentStep = step;
    }

    /// <summary>触发步骤级 CTS 取消（暂停门户用，唤醒当前步骤 await）。</summary>
    internal void CancelStep() => _stepCts?.Cancel();

    /// <summary>反查步骤 Id（暂停挂起区/归档步骤位置用）。未注册/空返回 null。</summary>
    internal string? GetStepId(IStep? step)
    {
        if (step is null)
            return null;
        foreach (var (id, s) in _steps)
            if (ReferenceEquals(s, step))
                return id;
        return null;
    }

    /// <summary>步骤推进循环--初始步骤 WaitInput（显式空闲态挂起），循环推进直到 Destroy（QI7a）。</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (Owner.IsDestroyed)
            throw new ObjectDisposedException(nameof(Agent));

        // 初始步骤：默认 WaitInput；读档恢复编排可经 SetInitialStep 预先注入（I8-a）
        if (_currentStep is null)
            _currentStep = _steps[StepIds.WaitInput];
        host.FlushPendingInputs(); // 消费启动窗口暂存的输入/重试（门户在 RunAsync 前接收的）

        while (_currentStep is not null && !ct.IsCancellationRequested)
        {
            // 步骤级 CTS（链接流程级）：暂停门户经 CancelStep 单独取消当前步骤 await（I5-a）
            _stepCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                // 捕获 RunAsync 任务（prestop 等待当前步骤自然完成用，阶段 4 G1）
                var task = _currentStep.RunAsync(_stepCts.Token);
                if (_currentStep is Step step)
                    step.CaptureRun(task);
                var result = await task.ConfigureAwait(false);
                _errorRetryCount = 0; // 成功完成一步即复位错误重试计数（阶段6：连续请求错误计数）

                // 阶段 4 G2：正常推进前停止待定检查——prestop 等当前步骤自然完成后的停驻拦截（不 Resolve、不推进）
                if (host.StopPending)
                {
                    host.ClearStopPending();
                    EnterIdle();
                    continue;
                }

                if (result.Terminated)
                {
                    host.PostFlowEvent(FlowIdleEvent.Instance); // 流程级：执行者投 Idle（终止）
                    _currentStep = null;
                    break;
                }

                // QI7a：推进目标为挂起步骤 WaitInput（显式空闲态）时，本轮流程结束，投 Idle 后停驻挂起
                if (result.NextStepId == StepIds.WaitInput)
                {
                    EnterIdle();
                }
                else
                {
                    _currentStep = Resolve(result.NextStepId);
                }

                // QI21=a：推进到 WaitInputStep 后，冲洗忙碌期间暂存的系统注入（grill 提问/审查请求/nag）
                if (_currentStep is WaitInputStep)
                    host.FlushPendingSystemInput();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 委托级/整体 CT 取消（硬终止）--传播让 AgentFlowModule.RunAsync 退出
                // R15 阶段4补充：收敛当前步骤，使 IsFlowIdle 返回 true（UI 不再显示"运行中"）
                _currentStep = null;
                throw;
            }
            catch (OperationCanceledException) when (host.PausePending)
            {
                // 暂停（I5-a）：旧步骤 await 受控退出，转 PausedStep（编辑安全窗口）
                var suspendedId = host.SuspendedStepId ?? GetStepId(_currentStep) ?? StepIds.WaitInput;
                host.ClearPausePending();
                _currentStep = new PausedStep(Owner, suspendedId);
                host.PostFlowEvent(FlowPausedEvent.Instance);
            }
            catch (OperationCanceledException) when (host.StopPending)
            {
                // 停止（阶段 4 G2）：stop 的取消路径——清标志 + 回 WaitInput + 投 Idle
                // （不发 FlowErrorEvent，区别于请求超时的软取消）
                host.ClearStopPending();
                EnterIdle();
            }
            catch (OperationCanceledException)
            {
                // 请求级 CT 软取消——发 FlowErrorEvent + 错误重试（阶段6：委托子 agent 退避重试，非委托回空闲挂起）
                host.PostFlowEvent(new FlowErrorEvent(
                    new TimeoutException("LLM 请求超时（请求级 CT 触发）")));
                await HandleFlowErrorAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // 异常经 Dataflow 传递：发错误事件 + 错误重试（阶段6：委托子 agent 退避重试，非委托回空闲挂起）
                System.Diagnostics.Debug.WriteLine($"[RunFlowSystem] Agent '{Owner.Id:N}' 异常退出步骤循环:\n{ex}");
                host.PostFlowEvent(new FlowErrorEvent(ex));
                await HandleFlowErrorAsync().ConfigureAwait(false);
            }
            finally
            {
                _stepCts?.Dispose();
                _stepCts = null;
            }
        }

        // R15 阶段4补充：循环退出（Terminated 或 ct 在循环边界取消）后收敛当前步骤，
        // 使 IsFlowIdle 返回 true。Terminated 路径已置 null，此处兜底覆盖"ct 循环边界取消退出"的极窄窗口。
        _currentStep = null;
    }

    /// <summary>
    /// 进入空闲（阶段 4 G3）：回 WaitInput + 投 Idle；主 agent 触发空闲自动归档（经 Owner 归档 System 调 Archive(AutoSave) + 滚动清理）。
    /// 供正常推进/停止待定/软取消/异常四分支复用（Q19：正常结束、用户中断、错误退出三来源均触发）。
    /// </summary>
    private void EnterIdle()
    {
        _currentStep = _steps[StepIds.WaitInput];
        host.PostFlowEvent(FlowIdleEvent.Instance);
        if (Owner.IsMainAgent)
            host.TriggerAutoSaveArchive();
    }

    /// <summary>
    /// 错误重试（阶段6，QI36b=a：DelegationFlowMonitor 错误退避重试收编）。
    /// 委托子 agent：退避 2s/4s/8s 后静默重试，达 3 次写 Failure 汇报 + 终止；
    /// 非委托 agent：回空闲挂起继续等下一输入（保持原行为）。
    /// </summary>
    private async Task HandleFlowErrorAsync()
    {
        if (Owner.GetModule<DelegationModule>() is not { } delegation)
        {
            EnterIdle();
            return;
        }

        _errorRetryCount++;
        if (_errorRetryCount >= MaxErrorRetries)
        {
            // 错误重试耗尽：写 Failure 汇报 + 终止（流程经 HasReport 自然收敛，不 ct 取消，Q33=a）
            delegation.WriteReport("Failure",
                """{"error":"委托执行失败","summary":"子 agent 连续请求失败超过阈值"}""");
            host.PostFlowEvent(FlowIdleEvent.Instance);
            _currentStep = null;
            return;
        }

        // 退避重试（2s/4s/8s）
        var backoff = _errorRetryCount switch
        {
            1 => TimeSpan.FromSeconds(2),
            2 => TimeSpan.FromSeconds(4),
            _ => TimeSpan.FromSeconds(8),
        };
        EnterIdle();
        await Task.Delay(backoff).ConfigureAwait(false);
        // 置重试暂存标志（而非 RequestRetry）——EnterIdle 后 WaitInputStep 尚未重新进入 RunAsync，
        // 此时 CurrentStep 已是 WaitInputStep 但 _retryTcs 未重建，RequestRetry 的 TryAcceptRetry 会命中
        // 旧 TCS 并在下一轮 RunAsync 重建时丢失，导致流程永久挂起在 WaitInputStep（卡死在第一次请求前）。
        host.SetPendingRetry(); // 静默重试（回 BuildContext，不写历史）
    }

    private IStep Resolve(string? id)
        => id is null ? throw new InvalidOperationException("NextStepId 为空但未 Terminated")
            : _steps.TryGetValue(id, out var s) ? s
            : throw new InvalidOperationException("未注册的步骤 id: " + id);
}
