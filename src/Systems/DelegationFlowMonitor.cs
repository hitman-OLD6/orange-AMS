namespace Orange.Ams;

using System.Text.Json;
using System.Threading.Channels;
using System.Threading.Tasks.Dataflow;

/// <summary>
/// 委托子 agent 流程监控--统一处理错误空闲与正常空闲。
/// 替代原 MonitorChildIdleAsync 的轮询模式，改为 FlowEvent 事件驱动。
/// 通过 FlowErrorEvent 先于 FlowIdleEvent 到达的顺序区分两种空闲：
/// - 错误空闲（API 请求失败）：指数退避重试，耗尽后写错误汇报并取消
/// - 正常空闲（LLM 返回无工具调用）：注入提醒，超限后取消
/// </summary>
internal static class DelegationFlowMonitor
{
    // 正常空闲阈值
    private const int MaxConsecutive = 3;
    private const int MaxTotal = 5;

    // 错误重试阈值
    private const int MaxErrorRetries = 3;

    /// <summary>
    /// 监控子 agent 流程事件：错误空闲走重试+退避，正常空闲走 nag+取消。
    /// 订阅子 agent 的 FlowEvent 流，事件驱动（无轮询延迟）。
    /// </summary>
    /// <param name="childAgent">被监控的子 agent。</param>
    /// <param name="module">委托后端模块（用于 WriteReport）。</param>
    /// <param name="linkedCts">委托级 CTS（用于取消子 agent）。</param>
    /// <param name="ct">取消令牌（通常为 linkedCts.Token）。</param>
    public static async Task MonitorAsync(
        Agent childAgent,
        DelegationBackendModule module,
        CancellationTokenSource linkedCts,
        CancellationToken ct)
    {
        var consecutiveIdle = 0;
        var totalIdle = 0;
        var errorRetryCount = 0;
        Exception? lastError = null;
        var lastEventWasError = false;

        // 订阅子 agent 的 FlowEvent 流
        var eventChannel = Channel.CreateUnbounded<FlowEvent>();
        var eventBlock = new ActionBlock<FlowEvent>(evt =>
        {
            eventChannel.Writer.TryWrite(evt);
        });
        var link = childAgent.AgentFlow!.EventBlock.LinkTo(eventBlock);

        try
        {
            while (await eventChannel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                if (childAgent.IsDestroyed) break;

                while (eventChannel.Reader.TryRead(out var evt))
                {
                    if (childAgent.IsDestroyed) break;

                    switch (evt)
                    {
                        case FlowErrorEvent errorEvent:
                            lastError = errorEvent.Error;
                            lastEventWasError = true;
                            break;

                        case ReplyReadyEvent:
                            // API 请求成功 -> 重置错误追踪状态
                            errorRetryCount = 0;
                            lastEventWasError = false;
                            break;

                        case FlowIdleEvent:
                            if (lastEventWasError)
                            {
                                // 错误导致的空闲 -> 重试逻辑
                                lastEventWasError = false;
                                errorRetryCount++;

                                if (errorRetryCount > MaxErrorRetries)
                                {
                                    // 重试耗尽 -> 写错误汇报 + 取消
                                    var errorJson = JsonSerializer.Serialize(new
                                    {
                                        error = "API请求连续失败",
                                        summary = $"子agent因API请求连续失败{MaxErrorRetries}次而终止",
                                        retryCount = MaxErrorRetries,
                                        lastError = new
                                        {
                                            type = lastError?.GetType().Name ?? "Unknown",
                                            message = lastError?.Message ?? "无错误信息"
                                        }
                                    });
                                    module.WriteReport("Failure", errorJson);
                                    linkedCts.Cancel();
                                    return;
                                }

                                // 指数退避：2s, 4s, 8s
                                var backoffSeconds = (int)Math.Pow(2, errorRetryCount);
                                await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), ct).ConfigureAwait(false);

                                if (childAgent.IsDestroyed) break;

                                // 静默重试：不注入文本到对话历史，仅驱动流程重新请求
                                childAgent.AgentFlow!.RequestRetry();
                            }
                            else
                            {
                                // 正常空闲（LLM 返回无工具调用）-> nag 逻辑
                                consecutiveIdle++;
                                totalIdle++;

                                var inGracePeriod = module is GrillCapableBackendModule grillModule && grillModule.IsInGracePeriod;

                                if (consecutiveIdle >= MaxConsecutive || totalIdle >= MaxTotal)
                                {
                                    // 3/5 阈值达限 -> cancel（宽限期内外一致）
                                    linkedCts.Cancel();
                                    return;
                                }

                                if (inGracePeriod)
                                {
                                    // 宽限期内未达阈值 -> 没收专用提示（d 类保留）
                                    childAgent.AgentFlow!.SubmitUserInput(
                                        "你已空闲且委托已超时。请立即调用 SubmitReport 提交汇报。其他工具已被禁用。");
                                }
                                else
                                {
                                    // 非宽限期未达阈值 -> nag 提醒（c 类保留）
                                    var reminder = GenerateReminder(childAgent);
                                    childAgent.AgentFlow!.SubmitUserInput(reminder);
                                }
                            }
                            break;
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // H2 修复：记录日志而非完全静默，否则监控线程静默退出后子 agent 空闲不再被检测
            System.Diagnostics.Debug.WriteLine(
                $"[DelegationFlowMonitor] 监控线程异常退出: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            link.Dispose();
            eventBlock.Complete();
        }
    }

    /// <summary>根据子 agent 当前状态生成空闲提醒文本。</summary>
    private static string GenerateReminder(Agent childAgent)
    {
        var grillDel = childAgent.GetModule<GrillDelegationModule>();
        var hasSubmitReport = childAgent.Role?.AllowedToolNames.Contains("ams_SubmitReport") == true;

        if (grillDel is not null && grillDel.Phase == GrillPhase.Alignment)
            return "你已空闲。在对齐阶段，你必须调用工具：使用 AskQuestion 向临时父提问，或使用 SwitchToImplementation 切换到实现阶段。不要用纯文本回复替代工具调用。";

        if (hasSubmitReport)
            return "你已空闲。你必须调用工具继续工作：使用 SubmitReport 提交汇报，或继续执行任务。不要用纯文本回复替代工具调用。";

        return "你已空闲。你必须调用工具继续工作。不要用纯文本回复替代工具调用。";
    }
}
