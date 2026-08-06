using System.Text.Json.Nodes;
using System.Threading.Tasks.Dataflow;

using Avalonia.Threading;

using Orange.Ams.AiService;
using Orange.Ams.App;
using Orange.Ams.Context;
using Orange.Ams.Serialization;
using Orange.Ams.UI.Signals;

namespace Orange.Ams.UI.Bridges;

/// <summary>
/// Avalonia 桥接 System--附着在 AvaloniaBridgeModule 上，承载事件循环 + 多 agent 聚合逻辑。
/// 每个 agent 的 EventBlock 独立 LinkTo，事件经 AgentEvent 包装携带 agentId。
/// ActionBlock 默认串行（MaxDegreeOfParallelism=1），StreamStartedEvent async 读取阻塞保证保序。
/// FlowEvent -> UiSignal 转换 + AgentRegistry 事件 -> AgentTreeChangedSignal。
/// 所有 UiSignal 经 Emit(CheckAccess) 投递到 UI 线程，VM 无需 Dispatcher.Post（ADR 0034）。
/// </summary>
internal sealed class AvaloniaBridgeSystem : SystemBase
{
    private readonly AvaloniaBridgeModule _module;
    private ActionBlock<AgentEvent>? _actionBlock;
    private TaskCompletionSource _idleTcs = new();
    private readonly Dictionary<Guid, IDisposable> _links = new();
    private bool _registryHandlersRegistered;

    /// <summary>包装事件携带 agentId，供按 agent 路由。</summary>
    internal record AgentEvent(Guid AgentId, FlowEvent Event);

    internal AvaloniaBridgeSystem(AvaloniaBridgeModule host, Agent owner)
        : base(host, owner)
    {
        _module = host;
    }

    /// <summary>统一发射入口：经 CheckAccess 判断线程后调 Module.RaiseSignal（保证 UI 线程）。</summary>
    internal void Emit(UiSignal signal)
    {
        if (Dispatcher.UIThread.CheckAccess())
            _module.RaiseSignal(signal);
        else
            Dispatcher.UIThread.Post(() => _module.RaiseSignal(signal));
    }

    /// <summary>建立主 agent 链接 + 订阅 AgentRegistry 生命周期事件（动态订阅子 agent EventBlock）。</summary>
    internal void SetupLink(AgentFlowModule agentFlow)
    {
        _actionBlock = new ActionBlock<AgentEvent>(HandleEventAsync);

        // 为主 agent 建立链接
        SubscribeAgent(Owner.Id, agentFlow.EventBlock);

        // 订阅 AgentRegistry 事件（动态聚合子 agent）
        if (!_registryHandlersRegistered)
        {
            AgentRegistry.AgentRegistered += OnAgentRegistered;
            AgentRegistry.AgentUnregistered += OnAgentUnregistered;
            AgentRegistry.TreeRefreshRequested += OnTreeRefreshRequested;
            _registryHandlersRegistered = true;
        }

        // 为已注册的其他 agent 建立链接（启动时可能已有子 agent）
        foreach (var agent in AgentRegistry.GetAll())
        {
            if (agent.Id != Owner.Id && !_links.ContainsKey(agent.Id))
                SubscribeAgent(agent.Id, agent.AgentFlow!.EventBlock);
        }
    }

    private void SubscribeAgent(Guid agentId, ISourceBlock<FlowEvent> eventBlock)
    {
        if (_links.ContainsKey(agentId)) return;

        var block = new ActionBlock<FlowEvent>(evt =>
            _actionBlock!.Post(new AgentEvent(agentId, evt)));
        var link = eventBlock.LinkTo(block);
        _links[agentId] = link;
    }

    private void OnAgentRegistered(Agent agent)
    {
        // 子 agent：建立事件链接
        if (agent.Id != Owner.Id && !_links.ContainsKey(agent.Id) && agent.AgentFlow is not null)
        {
            SubscribeAgent(agent.Id, agent.AgentFlow.EventBlock);
        }
        // 通知 UI 重建树（从 FlowMonitorModule 拉取）
        Emit(new AgentTreeChangedSignal(_module.BuildTreeDto()));
    }

    private void OnAgentUnregistered(Guid agentId)
    {
        if (_links.TryGetValue(agentId, out var link))
        {
            link.Dispose();
            _links.Remove(agentId);
        }
        Emit(new AgentTreeChangedSignal(_module.BuildTreeDto()));
    }

    /// <summary>子 agent 完全初始化后的树刷新回调（SubAgentBackendSystem 触发的延迟刷新）。</summary>
    private void OnTreeRefreshRequested()
    {
        Emit(new AgentTreeChangedSignal(_module.BuildTreeDto()));
    }

    /// <summary>FlowEvent -> UiSignal 转换分发。处理后触发脏标记树拉取。</summary>
    private async Task HandleEventAsync(AgentEvent evt)
    {
        switch (evt.Event)
        {
            case StreamStartedEvent started:
                Emit(new StreamStartSignal(evt.AgentId));
                // R2: 流式开始时刷新树（流式双保险，保证中断在第一次流式输出时可用）
                Emit(new AgentTreeChangedSignal(_module.BuildTreeDto()));
                try
                {
                    // C5 修复：使用多播读取器，支持多桥接层同时读取
                    await foreach (var chunk in started.CreateMulticastReader().ReadAllAsync().ConfigureAwait(false))
                    {
                        Emit(new StreamChunkSignal(evt.AgentId, MapChunk(chunk)));
                        if (chunk.Type == AiStreamChunkType.Done)
                            break;
                    }
                }
                catch
                {
                    // 流式错误静默--由 FlowErrorEvent 统一处理
                }
                finally
                {
                    Emit(new StreamEndSignal(evt.AgentId));
                }
                break;

            case ReplyReadyEvent reply:
                Emit(new ReplyUpdatedSignal(evt.AgentId, BuildReplyContent(reply.Entry), reply.Entry.BuildId));
                break;

            case ConversationClearedEvent:
                // ConversationModule.ClearEntries() 被调用 → 刷新 UI 对话历史使显示与后端一致
                _module.RefreshCurrentHistory(evt.AgentId);
                break;

            case FlowIdleEvent:
                // 仅主 Agent 的 Idle 信号设置 TCS（SubmitAndWaitAsync 等待的是主 Agent）
                if (evt.AgentId == Owner.Id)
                    _idleTcs.TrySetResult();
                // FQ1：中断标记在收到 FlowIdleEvent 后清除（软取消路径完成）
                _module.IsInterrupting = false;
                Emit(new FlowIdleSignal(evt.AgentId));
                // 主 agent 空闲自动存档（静默；同步执行于 ActionBlock 后台线程，不阻塞 UI）
                if (evt.AgentId == Owner.Id)
                    _module.AutoSaveMainAgent();
                break;

            case FlowErrorEvent error:
                // FQ1：中断（软取消）期间吞没 ErrorSignal，避免"LLM 请求超时"错误条目污染 UI
                if (!_module.IsInterrupting)
                    Emit(new ErrorSignal(evt.AgentId, ExtractErrorMessage(error.Error)));
                break;
        }

        // 脏标记：每事件后从 FlowMonitorModule 拉取整树快照
        Emit(new AgentTreeChangedSignal(_module.BuildTreeDto()));
    }

    /// <summary>内核 AiStreamChunk -> UI UiStreamChunk 映射。</summary>
    private static UiStreamChunk MapChunk(AiStreamChunk chunk)
    {
        var type = chunk.Type switch
        {
            AiStreamChunkType.Thinking => UiStreamChunkType.Thinking,
            AiStreamChunkType.Content => UiStreamChunkType.Text,
            AiStreamChunkType.Done => UiStreamChunkType.Done,
            AiStreamChunkType.Reset => UiStreamChunkType.Reset,
            _ => UiStreamChunkType.Text,
        };
        return new UiStreamChunk(chunk.Delta ?? "", type);
    }

    /// <summary>错误消息提取--输出完整异常信息（类型+消息+堆栈），便于定位根因。</summary>
    private static string ExtractErrorMessage(Exception ex) => ex.ToString();

    // ═══════════════════════════════════════════════════════════
    //  ReplyContentDto 构建（复用 Module 的逻辑，桥接层内部）
    // ═══════════════════════════════════════════════════════════

    private static ReplyContentDto BuildReplyContent(ParseResultEntry parseResult)
    {
        var assistant = parseResult.AssistantRecord;
        var content = assistant?.Content;
        var toolCalls = new List<ToolCallDto>();
        foreach (var (call, result) in parseResult.GetToolRecords())
        {
            toolCalls.Add(new ToolCallDto(
                call.FunctionName,
                UnicodeDecoder.Decode(call.ArgumentsJson),
                result is not null ? UnicodeDecoder.Decode(result.ResultJson) : null,
                DateTime.Now));
        }
        return new ReplyContentDto(content, assistant?.ThinkingContent, toolCalls);
    }

    internal void ResetIdle() => _idleTcs = new TaskCompletionSource();
    internal Task WaitForIdleAsync(CancellationToken ct) => _idleTcs.Task.WaitAsync(ct);
    internal void Complete() => _actionBlock?.Complete();
    internal Task Completion => _actionBlock?.Completion ?? Task.CompletedTask;

    /// <summary>手动触发树快照刷新（GUI 初始化时调用，补发 AgentRegistered 事件可能已错过的初始快照）。</summary>
    internal void RefreshTree()
    {
        Emit(new AgentTreeChangedSignal(_module.BuildTreeDto()));
    }

    /// <summary>清理：取消订阅 AgentRegistry 事件 + Dispose 所有链接。</summary>
    internal void Cleanup()
    {
        if (_registryHandlersRegistered)
        {
            AgentRegistry.AgentRegistered -= OnAgentRegistered;
            AgentRegistry.AgentUnregistered -= OnAgentUnregistered;
            AgentRegistry.TreeRefreshRequested -= OnTreeRefreshRequested;
            _registryHandlersRegistered = false;
        }
        foreach (var link in _links.Values)
            link.Dispose();
        _links.Clear();
    }
}
