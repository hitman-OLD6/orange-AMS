using System.Text.Json.Nodes;
using System.Threading.Channels;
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

    /// <summary>
    /// 统一发射入口：经 CheckAccess 判断线程后调 Module.RaiseSignal（保证 UI 线程）。
    /// priority 默认 Normal（null 解析为 Normal）；流式信号（StreamStart/ChunkBatch/StreamEnd）以
    /// Background 投递，保证用户输入（Input 优先级）不被流式渲染饿死（流式 UI 卡死修复）。
    /// 注：DispatcherPriority.Normal 非编译时常量，故用 nullable 参数 + 方法内解析。
    /// </summary>
    internal void Emit(UiSignal signal, DispatcherPriority? priority = null)
    {
        if (Dispatcher.UIThread.CheckAccess())
            _module.RaiseSignal(signal);
        else
            Dispatcher.UIThread.Post(() => _module.RaiseSignal(signal), priority ?? DispatcherPriority.Normal);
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

        // 为已注册的其他 agent 建立链接（启动时可能已有子 agent）——仅本 AT 的 agent（S2 多 AT 隔离）
        LinkOwnAtSubAgents();
    }

    /// <summary>判定 agent 是否属于本桥接所在 AT（= 其 AT 主 agent 为本桥接 Owner）。S2 多 AT 隔离依据。</summary>
    private bool IsOwnAtAgent(Agent agent)
        => agent.AgentTask?.MainAgent?.Id == Owner.Id;

    private void SubscribeAgent(Guid agentId, ISourceBlock<FlowEvent> eventBlock)
    {
        if (_links.ContainsKey(agentId)) return;

        var block = new ActionBlock<FlowEvent>(evt =>
            _actionBlock!.Post(new AgentEvent(agentId, evt)));
        var link = eventBlock.LinkTo(block);
        _links[agentId] = link;
    }

    /// <summary>
    /// 链接本 AT 全部已就绪子 agent 的 EventBlock（幂等，仅本 AT，S2 多 AT 隔离）。
    /// 根因（ui-selected-child-stream-refresh 二次回炉）：AgentBuilder.Create 在构造末尾即
    /// AgentRegistry.Register（触发 OnAgentRegistered），而 AgentTask 由委托后端在 Create 返回后设置
    /// → OnAgentRegistered 时 IsOwnAtAgent 恒 false，子 agent 事件断链，流式消息永不达 UI。
    /// 子 agent 完全初始化后（RequestTreeRefresh 时）AgentTask 已就绪，故在 OnTreeRefreshRequested 补链。
    /// </summary>
    private void LinkOwnAtSubAgents()
    {
        foreach (var agent in AgentRegistry.GetAll())
        {
            if (agent.Id != Owner.Id && IsOwnAtAgent(agent)
                && !_links.ContainsKey(agent.Id) && agent.AgentFlow is not null)
            {
                SubscribeAgent(agent.Id, agent.AgentFlow.EventBlock);
            }
        }
    }

    private void OnAgentRegistered(Agent agent)
    {
        // 子 agent：建立事件链接（仅本 AT 的 agent，S2 多 AT 隔离）
        if (agent.Id != Owner.Id && IsOwnAtAgent(agent)
            && !_links.ContainsKey(agent.Id) && agent.AgentFlow is not null)
        {
            SubscribeAgent(agent.Id, agent.AgentFlow.EventBlock);
        }
        // 通知 UI 重建树（仅本 AT 变化时；其他 AT 的 agent 注册不影响本 AT 树快照）
        if (IsOwnAtAgent(agent))
            Emit(new AgentTreeChangedSignal(_module.BuildTreeDto()));
    }

    private void OnAgentUnregistered(Guid agentId)
    {
        // 仅本 AT 链接过的 agent（含 Owner）注销才清理 + 刷新；其他 AT 的注销忽略
        var wasLinked = _links.ContainsKey(agentId);
        if (wasLinked)
        {
            _links[agentId].Dispose();
            _links.Remove(agentId);
        }
        if (wasLinked || agentId == Owner.Id)
            Emit(new AgentTreeChangedSignal(_module.BuildTreeDto()));
    }

    /// <summary>子 agent 完全初始化后的树刷新回调（SubAgentBackendSystem 触发的延迟刷新）。</summary>
    private void OnTreeRefreshRequested()
    {
        // 根因修复（ui-selected-child-stream-refresh 二次回炉）：子 agent 完全初始化后（AgentTask 已就绪）
        // 补链接此前因 AgentTask=null 未链接的 EventBlock，否则子 agent 流式事件永不达 UI。
        LinkOwnAtSubAgents();
        Emit(new AgentTreeChangedSignal(_module.BuildTreeDto()));
    }

    /// <summary>FlowEvent -> UiSignal 转换分发。处理后触发脏标记树拉取。</summary>
    private async Task HandleEventAsync(AgentEvent evt)
    {
        switch (evt.Event)
        {
            case StreamStartedEvent started:
                Emit(new StreamStartSignal(evt.AgentId), DispatcherPriority.Background);
                // R2: 流式开始时刷新树（流式双保险，保证中断在第一次流式输出时可用）
                Emit(new AgentTreeChangedSignal(_module.BuildTreeDto()));
                try
                {
                    // C5 修复：使用多播读取器，支持多桥接层同时读取
                    // 流式 UI 卡死修复：攒批聚合投递（时间窗口 50ms + 字符阈值 512 双触发），
                    // 从源头降低 UI 线程任务频率，保证用户输入可响应；流结束/Done 强制 flush 剩余。
                    await StreamChunksAsync(evt.AgentId, started.CreateMulticastReader());
                }
                catch
                {
                    // 流式错误静默--由 FlowErrorEvent 统一处理（剩余 pending 已在 StreamChunksAsync 的 finally 内 flush）
                }
                finally
                {
                    Emit(new StreamEndSignal(evt.AgentId), DispatcherPriority.Background);
                }
                break;

            case ReplyReadyEvent reply:
                // 流式 UI 卡死修复：ReplyUpdated 与流式信号同优先级（Background）投递，保证入队顺序=执行顺序。
                // 若保持 Normal，会插队到排队的流式批次之前，导致 VM 先移除流式条目再收到 StreamStart 创建重复条目。
                Emit(new ReplyUpdatedSignal(evt.AgentId, BuildReplyContent(reply.Entry), reply.Entry.BuildId),
                    DispatcherPriority.Background);
                // 上下文窗口占用量统计：每次 LLM 回复就绪后刷新估算 token 量
                EmitContextStats(evt.AgentId);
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
                // 重复条目修复：FlowIdleSignal 与流式轮次信号（StreamStart/ChunkBatch/StreamEnd/ReplyUpdated）
                // 同优先级 Background 投递，保证入队顺序=执行顺序。若保持 Normal 会插队到流式批次前执行，
                // 使 VM 先 LoadHistory（清空重建）再收到 ReplyUpdated → 同一条回复显示两次。
                Emit(new FlowIdleSignal(evt.AgentId), DispatcherPriority.Background);
                // 主 agent 空闲自动存档已内核化（阶段 4 G3，Q12-a）：RunFlowSystem 推进到 WaitInput 时经
                // AgentFlowModule.TriggerAutoSaveArchive 触发（fire-and-forget）。桥接层不再主动 Archive，
                // 仅保留 FlowIdleSignal 的 UI 消费（防双触发版本 +2）。
                // 旧触发（R8 防竞态逻辑）停用：
                // if (evt.AgentId == Owner.Id && !_module.IsRootArchived)
                //     _module.AutoSaveMainAgent();
                break;

            case FlowPausedEvent:
                // 暂停 = 编辑安全窗口：清除 IsBusy（主 VM 消费）。树刷新由末尾统一脏标记拉取承担。
                Emit(new FlowPausedSignal(evt.AgentId), DispatcherPriority.Background);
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

    /// <summary>
    /// 流式 chunk 聚合投递（流式 UI 卡死修复）：从多播 reader 读取 chunk，攒批到 pending，
    /// 时间窗口（50ms）或字符阈值（512）任一满足即发 <see cref="StreamChunkBatchSignal"/>；
    /// Done 到达即结束读取，最后强制 flush 剩余。全部以 Background 优先级投递（保证输入优先）。
    /// WaitToReadAsync + TryRead 避免同一 reader 并发 ReadAsync 的竞态，且稀疏数据下时间窗口正确生效。
    /// </summary>
    private async Task StreamChunksAsync(Guid agentId, ChannelReader<AiStreamChunk> reader)
    {
        const int FlushCharThreshold = 512;
        const int FlushIntervalMs = 50;

        var pending = new List<UiStreamChunk>();
        var pendingChars = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var done = false;

        try
        {
            while (!done)
            {
                // flush 检查：时间窗口或字符阈值任一满足且有内容
                if (pending.Count > 0
                    && (pendingChars >= FlushCharThreshold || sw.ElapsedMilliseconds >= FlushIntervalMs))
                {
                    // 漏字修复：Emit 是异步 Post 到 UI 线程，必须传 pending 的快照拷贝（ToList），
                    // 否则 UI 处理前 pending 已被 Clear/复用填充，VM 读到空或错位的批次导致漏字。
                    Emit(new StreamChunkBatchSignal(agentId, pending.ToList()), DispatcherPriority.Background);
                    pending.Clear();
                    pendingChars = 0;
                    sw.Restart();
                }

                if (!await reader.WaitToReadAsync().ConfigureAwait(false))
                    break; // channel 完成，无更多数据

                while (reader.TryRead(out var chunk))
                {
                    if (chunk.Type == AiStreamChunkType.Done)
                    {
                        // 工具等待指示器：Done 且该轮以工具调用结束 → 进入工具执行阶段（无 UI 事件真空）。
                        // 发 ToolAwaitSignal 让流式条目在正文下方显示等待动画（三点渐变）。
                        if (chunk.FinalResponse?.ToolCalls is { Count: > 0 })
                            Emit(new ToolAwaitSignal(agentId), DispatcherPriority.Background);
                        done = true; // Done：结束读取（不入 pending，由调用方 finally 发 StreamEnd）
                        break;
                    }
                    var mapped = MapChunk(chunk);
                    pending.Add(mapped);
                    pendingChars += mapped.Content.Length;
                }
            }
        }
        finally
        {
            // 流结束/异常：强制 flush 剩余（同样传快照拷贝）
            if (pending.Count > 0)
                Emit(new StreamChunkBatchSignal(agentId, pending.ToList()), DispatcherPriority.Background);
        }
    }

    /// <summary>错误消息提取--输出完整异常信息（类型+消息+堆栈），便于定位根因。</summary>
    private static string ExtractErrorMessage(Exception ex) => ex.ToString();

    /// <summary>上下文窗口占用量统计：读取当前 agent 的估算 token 量并 Emit 信号（每次 LLM 回复就绪后调用）。</summary>
    private void EmitContextStats(Guid agentId)
    {
        var flow = AgentRegistry.Get(agentId)?.AgentFlow;
        var req = flow?.CurrentAiRequest;
        var dto = new ContextStatsDto(
            flow?.CurrentContextTokenEstimate ?? 0,
            req?.Messages.Count ?? 0,
            req?.Tools?.Count ?? 0);
        Emit(new ContextStatsSignal(agentId, dto), DispatcherPriority.Background);
    }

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
