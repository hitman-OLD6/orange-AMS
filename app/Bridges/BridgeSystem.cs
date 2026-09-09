namespace Orange.Ams.Bridges;

using System.Threading.Tasks.Dataflow;
using Orange.Ams.AiService;

/// <summary>
/// 桥接 System——附着在桥接模块上，承载事件循环逻辑。
/// 内部创建 ActionBlock&lt;FlowEvent&gt;（默认 MaxDegreeOfParallelism=1，串行处理），
/// 在 CreateSystems 时通过 BroadcastBlock.LinkTo 建立数据流管道。
/// BroadcastBlock 保序 + ActionBlock 串行 = SubmitAndWaitAsync 的 TCS 在 FlowIdleEvent
/// 处理完后 TrySetResult，保证所有输出已完成。
/// ADR 0029：从内核迁移到 app 层。
/// </summary>
internal sealed class BridgeSystem(BridgeModule host, Agent owner) : SystemBase(host, owner)
{
    private readonly IOutputRenderer _renderer = host.Renderer;
    private ActionBlock<FlowEvent>? _actionBlock;
    private TaskCompletionSource _idleTcs = new();
    private IDisposable? _linkDisposable;

    /// <summary>建立 Dataflow 链接（由 BridgeModule.CreateSystems 调用）。</summary>
    internal void SetupLink(AgentFlowModule agentFlow)
    {
        _actionBlock = new ActionBlock<FlowEvent>(HandleEventAsync);
        _linkDisposable = agentFlow.EventBlock.LinkTo(_actionBlock);
    }

    /// <summary>
    /// 串行处理事件。StreamStartedEvent 的 async 读取会阻塞 ActionBlock，
    /// 确保 ReplyReadyEvent 在流式完成后才处理。
    /// </summary>
    private async Task HandleEventAsync(FlowEvent evt)
    {
        switch (evt)
        {
            case StreamStartedEvent started:
                _renderer.OnStreamStart();
                try
                {
                    // C5 修复：使用多播读取器，支持多桥接层同时读取
                    await foreach (var chunk in started.CreateMulticastReader().ReadAllAsync().ConfigureAwait(false))
                    {
                        _renderer.OnStreamChunk(chunk);
                        if (chunk.Type == AiStreamChunkType.Done)
                            break;
                    }
                }
                catch (Exception)
                {
                    // 流式错误静默——由 FlowErrorEvent 统一处理
                }
                finally
                {
                    _renderer.OnStreamEnd();
                }
                break;

            case ReplyReadyEvent reply:
                _renderer.RenderReply(reply.Entry);
                break;
            case FlowIdleEvent:
                _idleTcs.TrySetResult();
                break;
            case FlowErrorEvent error:
                _renderer.RenderError(error.Error);
                break;
        }
    }

    /// <summary>重置空闲等待（每轮用户输入前调用）。</summary>
    internal void ResetIdle() => _idleTcs = new TaskCompletionSource();

    /// <summary>等待 FlowIdleEvent 到达（ct 取消时抛 OperationCanceledException）。</summary>
    internal Task WaitForIdleAsync(CancellationToken ct) => _idleTcs.Task.WaitAsync(ct);

    /// <summary>通知 ActionBlock 不再接收新消息。</summary>
    internal void Complete() => _actionBlock?.Complete();

    /// <summary>ActionBlock 完成任务（所有缓冲消息处理完后完成）。</summary>
    internal Task Completion => _actionBlock?.Completion ?? Task.CompletedTask;

    /// <summary>清理 Dataflow 链接。</summary>
    internal void Cleanup() => _linkDisposable?.Dispose();
}
