namespace Orange.Ams;

using System.Threading.Channels;
using Orange.Ams.AiService;
using Orange.Ams.Context;

/// <summary>
/// 流程事件 sealed 子类聚合--ReplyReadyEvent/FlowIdleEvent/FlowErrorEvent/StreamStartedEvent。
/// </summary>

/// <summary>回复就绪事件--持 ParseResultEntry（引用非拷贝），核心流程每轮回复解析完成后发出。</summary>
public sealed class ReplyReadyEvent : FlowEvent
{
    /// <summary>本轮回复的解析结果条目。</summary>
    public ParseResultEntry Entry { get; }

    public ReplyReadyEvent(ParseResultEntry entry)
    {
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
    }
}

/// <summary>
/// 流程空闲事件--无数据单例，一次用户输入触发的完整流程（含自循环）结束时发出。
/// 触发条件：无工具调用时立即发出；有工具调用时等待层表条件满足后发出（ADR 0024）。
/// </summary>
public sealed class FlowIdleEvent : FlowEvent
{
    /// <summary>单例实例。</summary>
    public static FlowIdleEvent Instance { get; } = new();

    private FlowIdleEvent() { }
}

/// <summary>
/// 对话清空事件——ConversationModule.ClearEntries() 被调用时发出。
/// 桥接层监听后刷新 UI 对话历史显示，确保 UI 与后端数据一致。
/// </summary>
public sealed class ConversationClearedEvent : FlowEvent
{
    /// <summary>单例实例。</summary>
    public static ConversationClearedEvent Instance { get; } = new();

    private ConversationClearedEvent() { }
}

/// <summary>流程错误事件--持 Exception，流程异常时发出，为后续 agent 级错误重试铺路。</summary>
public sealed class FlowErrorEvent : FlowEvent
{
    /// <summary>流程异常。</summary>
    public Exception Error { get; }

    public FlowErrorEvent(Exception error)
    {
        Error = error ?? throw new ArgumentNullException(nameof(error));
    }
}

/// <summary>
/// 流式开始事件--持 ChannelReader&lt;AiStreamChunk&gt;，ApiRequestSystem 在流式开始时发出。
/// 桥接层收到后从 Reader 读取 chunk 增量渲染。
/// C5 修复：支持多桥接层同时读取，通过 CreateMulticastReader 创建独立读取器。
/// </summary>
public sealed class StreamStartedEvent : FlowEvent
{
    /// <summary>流式 chunk 读取器（单消费者，向后兼容）。</summary>
    public ChannelReader<AiStreamChunk> Reader { get; }

    private StreamMulticaster? _multicaster;

    public StreamStartedEvent(ChannelReader<AiStreamChunk> reader)
    {
        Reader = reader ?? throw new ArgumentNullException(nameof(reader));
    }

    /// <summary>
    /// C5 修复：创建多播读取器。多个桥接层可各自调用此方法获取独立读取器，
    /// 共享同一数据源，避免单消费者 ChannelReader 被一个桥接层独占导致另一个卡死。
    /// </summary>
    public ChannelReader<AiStreamChunk> CreateMulticastReader()
    {
        if (_multicaster is null)
        {
            lock (this)
            {
                _multicaster ??= new StreamMulticaster(Reader);
            }
        }
        return _multicaster.CreateSubscriber();
    }
}

/// <summary>
/// C5 修复：流式多播器--从单消费者 ChannelReader 读取数据并广播到多个订阅 Channel。
/// 第一个订阅者创建时启动 pump 任务，后续订阅者共享同一 pump。
/// </summary>
internal sealed class StreamMulticaster
{
    private readonly ChannelReader<AiStreamChunk> _source;
    private readonly List<Channel<AiStreamChunk>> _subscribers = new();
    private readonly object _lock = new();
    private int _pumpStarted;

    public StreamMulticaster(ChannelReader<AiStreamChunk> source)
    {
        _source = source;
    }

    public ChannelReader<AiStreamChunk> CreateSubscriber()
    {
        var channel = Channel.CreateUnbounded<AiStreamChunk>();
        lock (_lock)
        {
            _subscribers.Add(channel);
        }
        EnsurePumpStarted();
        return channel.Reader;
    }

    private void EnsurePumpStarted()
    {
        if (Interlocked.Exchange(ref _pumpStarted, 1) == 1) return;
        _ = PumpAsync();
    }

    private async Task PumpAsync()
    {
        try
        {
            await foreach (var chunk in _source.ReadAllAsync().ConfigureAwait(false))
            {
                lock (_lock)
                {
                    foreach (var sub in _subscribers)
                        sub.Writer.TryWrite(chunk);
                }
            }
        }
        catch
        {
            // 源读取异常：完成所有订阅者
        }
        finally
        {
            lock (_lock)
            {
                foreach (var sub in _subscribers)
                    sub.Writer.TryComplete();
            }
        }
    }
}
