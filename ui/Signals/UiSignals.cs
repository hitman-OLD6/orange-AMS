using Orange.Ams.UI.ViewModels;

namespace Orange.Ams.UI.Signals;

/// <summary>
/// UI 信号基类--桥接层向 VM 投递的统一消息类型。
/// 桥接层从 FlowEvent 转换或从 UI 输入门户派生，VM 经 switch 分发处理。
/// 所有信号经 AvaloniaBridgeSystem.Emit 投递（保证 UI 线程），VM 无需 Dispatcher.Post。
/// AgentId 为 Guid.Empty 表示非单 agent 信号（全局/视图状态型）。
/// </summary>
public abstract record UiSignal(Guid AgentId)
{
    /// <summary>信号所属 [AT] 标识（= 主 agent Id）；由桥接层 <see cref="Bridges.AvaloniaBridgeModule.RaiseSignal"/> 统一注入（S2 多 AT 分流依据）。</summary>
    public Guid AtId { get; init; }
}

// ═══════════════════════════════════════════════════════════
//  FlowEvent 转换信号（桥接 System.HandleEventAsync 产出）
// ═══════════════════════════════════════════════════════════

/// <summary>回复更新信号（来源：FlowEvent.ReplyReadyEvent）。BuildId 供中栏条目编辑定位（ADR 0033）。</summary>
public sealed record ReplyUpdatedSignal(Guid AgentId, ReplyContentDto Content, string BuildId) : UiSignal(AgentId);

/// <summary>流式开始信号（来源：FlowEvent.StreamStartedEvent）。</summary>
public sealed record StreamStartSignal(Guid AgentId) : UiSignal(AgentId);

/// <summary>流式块信号（来源：FlowEvent.StreamStartedEvent 循环）。单发防御路径（聚合正常时不使用）。</summary>
public sealed record StreamChunkSignal(Guid AgentId, UiStreamChunk Chunk) : UiSignal(AgentId);

/// <summary>
/// 流式块批量信号（来源：FlowEvent.StreamStartedEvent 循环聚合）。桥接层攒批后按批次投递，
/// 降低 UI 线程任务频率（防输入饿死）。VM 循环处理批次内 chunk（Thinking/Reset/Content 按序生效）。
/// </summary>
public sealed record StreamChunkBatchSignal(Guid AgentId, IReadOnlyList<UiStreamChunk> Chunks) : UiSignal(AgentId);

/// <summary>流式结束信号（来源：FlowEvent.StreamStartedEvent 结束）。</summary>
public sealed record StreamEndSignal(Guid AgentId) : UiSignal(AgentId);

/// <summary>流程空闲信号（来源：FlowEvent.FlowIdleEvent）。</summary>
public sealed record FlowIdleSignal(Guid AgentId) : UiSignal(AgentId);

/// <summary>流程暂停信号（来源：FlowEvent.FlowPausedEvent）。agent 进入暂停态（PausedStep 替换当前步骤）时发出，供 UI 清除 IsBusy（编辑安全窗口）。</summary>
public sealed record FlowPausedSignal(Guid AgentId) : UiSignal(AgentId);

/// <summary>工具等待信号（来源：桥接层流式循环 Done chunk 且 FinalResponse.ToolCalls 非空）。
/// 流式轮次以工具调用结束 → agent 进入工具执行阶段（无 UI 事件真空）——通知流式条目显示等待指示器。</summary>
public sealed record ToolAwaitSignal(Guid AgentId) : UiSignal(AgentId);

/// <summary>流程中断信号（来源：门户 Interrupt，携带目标 AgentId）。</summary>
public sealed record FlowInterruptedSignal(Guid AgentId) : UiSignal(AgentId);

/// <summary>错误信号（来源：FlowEvent.FlowErrorEvent）。</summary>
public sealed record ErrorSignal(Guid AgentId, string Message) : UiSignal(AgentId);

/// <summary>上下文窗口占用量统计信号（来源：桥接层 ReplyReadyEvent 后估算，供 UI 统计条刷新）。</summary>
public sealed record ContextStatsSignal(Guid AgentId, ContextStatsDto Stats) : UiSignal(AgentId);

// ═══════════════════════════════════════════════════════════
//  AgentRegistry 事件信号
// ═══════════════════════════════════════════════════════════

/// <summary>Agent 树变化信号（来源：AgentRegistry 注册/注销事件，AgentId=Guid.Empty 表示全局变化）。</summary>
public sealed record AgentTreeChangedSignal(IReadOnlyList<AgentTreeNodeDto> RootNodes) : UiSignal(Guid.Empty);

// ═══════════════════════════════════════════════════════════
//  UI 输入门户信号
// ═══════════════════════════════════════════════════════════

/// <summary>用户输入提交信号（来源：门户 Submit，fire-and-forget）。</summary>
public sealed record UserInputSubmittedSignal(Guid AgentId, string Text) : UiSignal(AgentId);

/// <summary>Agent 选中信号（来源：门户 SelectAgent，纯视图状态型）。</summary>
public sealed record AgentSelectedSignal(Guid AgentId, bool IsArchived, string? ArchiveId) : UiSignal(AgentId);

/// <summary>历史加载信号（来源：门户 SelectAgent 活跃节点，仅含活跃节点历史）。</summary>
public sealed record HistoryLoadedSignal(Guid AgentId, IReadOnlyList<HistoryEntryDto> Entries) : UiSignal(AgentId);

/// <summary>Agent 信息信号（来源：门户 SelectAgent，活跃/归档均发）。</summary>
public sealed record AgentInfoSignal(AgentInfoDto Info) : UiSignal(Guid.Empty);

/// <summary>对话条目选中信号（来源：门户 SelectChatItem，纯视图状态型）。</summary>
public sealed record ChatItemSelectedSignal(ChatItemViewModel Item) : UiSignal(Guid.Empty);


