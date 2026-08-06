namespace Orange.Ams.Systems;

using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Tools;

/// <summary>
/// 流程编排机制 - 附着在 AgentFlowModule 上，作为 agent 核心流程的最终调用入口。
/// 编排五步流程：构建上下文 -> 发送请求 -> 接收回复 -> 解析回复 -> 控制权交换。
/// ADR 0026：阻塞默认 - 有工具调用 return 等待 LayerCompleteSignal；无工具调用 + 无未完成阻塞 layer -> FlowIdle。
/// _flowState 去重：FlowState 枚举 Drive 状态转换。
/// 请求级 CT（IRequestCancellationTokenContributor）：每轮 LLM 请求前读取，与委托级 ct 组合为 linkedCt。
///   请求级 CT 取消（软取消）-> 不发 FlowErrorEvent，只发 FlowIdleEvent，子 Agent 继续 await foreach。
///   委托级 CT 取消（硬终止）-> 传播异常，RunAsync 退出。
///   DelegationForceAbortException -> rethrow，传播到 DelegationHandlerSystem 返回 Error。
/// </summary>
public sealed class RunFlowSystem(
    AgentFlowModule host,
    Agent owner,
    ContextBuildSystem contextBuild,
    AiServiceSelectionSystem selection,
    ApiRequestSystem request,
    ReplyParseSystem replyParse,
    RoleSwitchSystem roleSwitch) : SystemBase(host, owner)
{
    /// <summary>当前流程状态——取代原 _isFlowIdle bool。</summary>
    private FlowState _flowState = FlowState.Idle;

    /// <summary>委托子 agent 空回复重试计数器（防无限循环）。</summary>
    private int _idleRetryCount;

    /// <summary>最大空回复静默重试次数。</summary>
    private const int MaxIdleRetries = 1;

    /// <summary>grill 临时 agent（临时父/验收者）无工具调用强制重试计数器（D2，ADR 0038）。</summary>
    private int _grillTempRetryCount;

    /// <summary>grill 临时 agent 最大强制重试次数，超限后 FlowIdle 交监控 nag 兜底。</summary>
    private const int MaxGrillTempRetries = 2;

    /// <summary>供外部查询当前流程状态。</summary>
    internal FlowState FlowState => _flowState;

    /// <summary>供外部（AgentFlowModule、桥接层）查询当前是否空闲，避免将 UserInputSignal 投递到忙状态的 agent。</summary>
    internal bool IsFlowIdle => _flowState == FlowState.Idle;

    /// <summary>
    /// 主循环：await foreach 读取信号 -> 执行流程迭代 -> 回到等待。
    /// 由 DebugSystem 或未来外部桥接机制显式调用，阻塞运行直到 ct 取消或 Channel 关闭。
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (Owner.IsDestroyed)
            throw new ObjectDisposedException(nameof(Agent));
        try
        {
            await foreach (var signal in host.Reader.ReadAllAsync(ct))
            {
                await ExecuteFlowIterationAsync(signal, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            // R1: 所有退出路径（Cancel/异常/正常完成）都归位 Idle，
            // 防止 UI 懒拉取到残留的 Running/WaitingLayer 状态
            _flowState = FlowState.Idle;
        }
    }

    /// <summary>执行一次流程迭代（五步流程 + 阻塞默认控制权交换 + FlowEvent 通知，ADR 0026）。</summary>
    private async Task ExecuteFlowIterationAsync(FlowSignal signal, CancellationToken ct)
    {
        // LayerCompleteSignal：检查 FlowState 去重（ADR 0026）
        if (signal is LayerCompleteSignal)
        {
            if (_flowState == FlowState.Idle)
                return; // 陈旧信号 - 流程已空闲，忽略
            // flowState != FlowState.Idle -> 进入 while 循环（fall through）
        }
        else if (signal is LayerIdleSignal)
        {
            // 异步层完成：不触发 LLM 请求，仅回到 IDLE（若无阻塞层 pending）
            if (_flowState == FlowState.Idle)
                return; // 已空闲，忽略
            if (!Owner.ToolRegistry!.HasPendingBlockingLayer())
            {
                host.PostFlowEvent(FlowIdleEvent.Instance);
                _flowState = FlowState.Idle;
            }
            return;
        }
        else if (signal is UserInputSignal userInput)
        {
            // 防卫：agent 繁忙时拒绝新用户输入。
            // 注意：不在此处发 FlowErrorEvent，因为 DelegationFlowMonitor 会将 FlowErrorEvent 误解为
            // 子 agent 的 API 请求失败，触发错误重试逻辑导致委托快速失败
            if (_flowState != FlowState.Idle)
                return;
            // 步骤 0：添加用户输入到对话历史 + 重置空闲标志
            Owner.Conversation!.AddUserInput(userInput.Content);
            _flowState = FlowState.Running;
        }
        else if (signal is RetryRequestSignal)
        {
            // 静默重试：Idle 时接受并进入 while 循环（不调 AddUserInput），非 Idle 时忽略（陈旧信号）
            if (_flowState != FlowState.Idle)
                return;
            _flowState = FlowState.Running;
            // fall through 到 while 循环
        }
        else if (signal is RoleSwitchSignal roleSwitchSignal)
        {
            // Role 切换：查找 RoleDefinition -> ApplyRole 换数据 -> ConfigSystem.Remerge
            // 不 fall through 到 while 循环--RoleSwitchSignal 总是在工具执行期间投递，
            // 后续的 LayerCompleteSignal 会自然驱动 while 循环，避免双重 API 请求。
            try
            {
                roleSwitch.SwitchRole(roleSwitchSignal.TargetRoleId);
                _flowState = FlowState.Running;
                return; // 回到 await foreach，等待 LayerCompleteSignal 驱动
            }
            catch (Exception ex)
            {
                host.PostFlowEvent(new FlowErrorEvent(ex));
                host.PostFlowEvent(FlowIdleEvent.Instance);
                _flowState = FlowState.Idle;
                return;
            }
        }

        // 自驱动循环（ADR 0026：阻塞默认 - 有工具调用 return 等待 LayerCompleteSignal）
        _flowState = FlowState.Running;
        while (true)
        {
            try
            {
                // 步骤 1：构建上下文
                var aiRequest = contextBuild.Execute();

                // 步骤 2a：构造 AiRequestContext
                var ctx = selection.BuildContext(aiRequest);

                // 步骤 2b：读取请求级 CT（每轮读取最新值），与委托级 ct 组合为 linkedCt
                // H3 修复：使用 CreateLinkedTokenSource 合并所有 contributor 的 CT
                // 原代码循环覆盖 requestCt，只有最后一个 contributor 的 Token 生效
                var requestCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var hasRequestCt = false;
                CancellationTokenSource? previousCts = null;
                foreach (var contributor in Owner.AllModules.OfType<IRequestCancellationTokenContributor>())
                {
                    if (contributor.RequestCancellationToken.CanBeCanceled)
                    {
                        previousCts = requestCts;
                        requestCts = CancellationTokenSource.CreateLinkedTokenSource(
                            requestCts.Token, contributor.RequestCancellationToken);
                        previousCts.Dispose(); // B2 修复：释放旧 CTS 避免资源泄漏
                        hasRequestCt = true;
                    }
                }
                using var linkedCts = requestCts;
                if (!hasRequestCt)
                    linkedCts.CancelAfter(Owner.Config!.DefaultRequestTimeout);

                // 步骤 2c：发送请求 + 步骤 3：接收回复
                var aiResponse = await request.ExecuteAsync(ctx, aiRequest, linkedCts.Token).ConfigureAwait(false);

                // 步骤 4：解析回复
                var parseResult = await replyParse.ParseAsync(aiResponse, ct).ConfigureAwait(false);

                // 发送回复就绪事件（每轮回复解析完成后发出）
                host.PostFlowEvent(new ReplyReadyEvent(parseResult.Entry));

                // 步骤 5：控制权交换（阻塞默认，ADR 0026）
                if (!parseResult.HasToolCalls)
                {
                    // 无工具调用 -> 检查是否有未完成阻塞 layer
                    if (Owner.ToolRegistry!.HasPendingBlockingLayer())
                    {
                        // 有未完成阻塞 layer -> 等待 LayerCompleteSignal（不 FlowIdle）
                        _flowState = FlowState.WaitingLayer;
                        return; // 退出循环，回到 await foreach
                    }
                    // 无未完成阻塞 layer -> 检查是否为委托子 agent 空回复（静默重试）
                    if (Owner.GetModule<DelegationModule>() is not null && _idleRetryCount < MaxIdleRetries)
                    {
                        _idleRetryCount++;
                        // 静默重试：不注入文本到对话历史，直接 continue 重新请求 LLM
                        continue;
                    }
                    // 无未完成阻塞 layer -> grill 临时 agent（临时父/验收者）无工具回复：强制重试（D2）
                    var isGrillTempAgent = Owner.GetModule<GrillAnswererModule>() is not null
                        || Owner.GetModule<GrillReviewerModule>() is not null;
                    if (isGrillTempAgent && _grillTempRetryCount < MaxGrillTempRetries)
                    {
                        _grillTempRetryCount++;
                        Owner.Conversation!.AddUserInput(
                            "本轮回复未包含工具调用。你的每轮回复必须包含工具调用：" +
                            "临时父须编辑需求文档后调用 AnswerComplete；验收者通过时先调 GetDelegationSchema 再调 AcceptAndReport，驳回时调 RejectWithFeedback。");
                        continue; // 强制重试，重新请求 LLM
                    }
                    // 重试耗尽或非 grill 临时 agent -> 流程空闲
                    _idleRetryCount = 0;
                    _grillTempRetryCount = 0;
                    host.PostFlowEvent(FlowIdleEvent.Instance);
                    _flowState = FlowState.Idle;
                    return; // 退出循环，回到 await foreach
                }

                // 有工具调用 -> 重置空回复计数器 + 等待 LayerCompleteSignal
                _idleRetryCount = 0;
                _grillTempRetryCount = 0;
                _flowState = FlowState.WaitingLayer;
                return; // 退出循环，回到 await foreach
            }
            catch (DelegationForceAbortException)
            {
                // 强制终止 - 不吞没，传播到 RunAsync -> DelegationHandlerSystem catch (Exception) 返回 Error
                throw;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 委托级/整体 CT 取消（硬终止）——预期行为，静默传播让 RunAsync 退出。
                // 不发送 FlowErrorEvent：取消是正常中止而非错误，避免 UI 误报
                // "TaskCanceledException: A task was canceled."。调用方（委托后端/桥接层）
                // 既有 catch (OperationCanceledException) 将取消映射为对应汇报（R1/R3）。
                throw;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // 请求级 CT 取消（软取消）- 发 FlowErrorEvent 便于诊断 + FlowIdleEvent 回到 await foreach
                host.PostFlowEvent(new FlowErrorEvent(
                    new TimeoutException("LLM 请求超时（请求级 CT 触发）")));
                host.PostFlowEvent(FlowIdleEvent.Instance);
                _flowState = FlowState.Idle;
                return; // 退出循环，回到 await foreach
            }
            catch (Exception ex)
            {
                // 异常经 Dataflow 传递：发错误事件 + 空闲事件
                System.Diagnostics.Debug.WriteLine($"[RunFlowSystem] Agent '{Owner.Id:N}' Role='{Owner.Role?.RoleId}' 异常退出while循环:\n{ex}");
                host.PostFlowEvent(new FlowErrorEvent(ex));
                host.PostFlowEvent(FlowIdleEvent.Instance);
                _flowState = FlowState.Idle;
                return; // 退出循环，回到 await foreach 挂起
            }
        }
    }
}
