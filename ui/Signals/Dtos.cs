namespace Orange.Ams.UI.Signals;

// ═══════════════════════════════════════════════════════════
//  Agent 三状态与归档原因（R2/R3）
// ═══════════════════════════════════════════════════════════

/// <summary>Agent 展示态（从内核步骤机映射）：活跃（呼吸）/ 等待句柄（常亮）/ 空闲（熄灭）/ 归档。不再由桥接层推断。</summary>
public enum AgentNodeState
{
    Active,
    WaitingHandles,
    Idle,
    Archived,
}

/// <summary>归档原因分类（R3）：运行时中断/完成汇报。仅归档节点非空。</summary>
public enum ArchiveReasonKind
{
    RuntimeInterrupted,
    ReportSubmitted,
}

// ═══════════════════════════════════════════════════════════
//  流式块
// ═══════════════════════════════════════════════════════════

/// <summary>UI 流式块类型（映射内核 AiStreamChunkType，但不引用内核命名空间）。</summary>
public enum UiStreamChunkType
{
    Text,
    Thinking,
    Done,

    /// <summary>流重置——网络波动重试时清空已显示内容，重新渲染。</summary>
    Reset,
}

/// <summary>UI 流式块 DTO。</summary>
public sealed record UiStreamChunk(string Content, UiStreamChunkType Type);

// ═══════════════════════════════════════════════════════════
//  回复内容
// ═══════════════════════════════════════════════════════════

/// <summary>工具调用 DTO（内核 ToolCallRecord + ToolResultRecord 的 UI 投影）。Timestamp 为该工具调用记录的内核生成时间（本地时间）。</summary>
public sealed record ToolCallDto(string Name, string ArgsJson, string? ResultJson, DateTime Timestamp);

/// <summary>回复内容 DTO（内核 ParseResultEntry 的 UI 投影）。</summary>
public sealed record ReplyContentDto(string? Content, string? ThinkingContent, IReadOnlyList<ToolCallDto> ToolCalls);

// ═══════════════════════════════════════════════════════════
//  对话历史条目
// ═══════════════════════════════════════════════════════════

/// <summary>对话历史条目 DTO 基类。</summary>
public abstract record HistoryEntryDto;

/// <summary>用户输入历史条目 DTO。</summary>
public sealed record UserInputEntryDto(string Text, DateTime Timestamp, string BuildId) : HistoryEntryDto;

/// <summary>回复历史条目 DTO。</summary>
public sealed record ReplyEntryDto(ReplyContentDto Reply, DateTime Timestamp, string BuildId) : HistoryEntryDto;

// ═══════════════════════════════════════════════════════════
//  Agent 信息
// ═══════════════════════════════════════════════════════════

/// <summary>可编辑模块 DTO（ADR 0033 IQ3 方案 a）。供监视器展示模块列表 + 点击进入编辑。</summary>
public sealed record EditableModuleDto(
    string ModuleTypeId,
    string DisplayName,
    string TypeName,
    bool CanEdit = true);

/// <summary>可删除模块 DTO。供监视器展示可删除模块列表 + 点击确认删除。CanDelete=false 时按钮置灰（如运行中的委托后端）。</summary>
public sealed record DeletableModuleDto(
    string ModuleTypeId,
    string DisplayName,
    bool CanDelete);

/// <summary>委托信息 DTO（agent 作为子 agent 被委托的信息）。</summary>
public sealed record DelegationInfoDto(
    string ParentAgentIdShort,
    string DelegationTypeId,
    string FormattedDelegationPreview);

/// <summary>子委托信息 DTO（agent 作为父发起的委托）。</summary>
public sealed record SubDelegationInfoDto(
    string DelegationIdShort,
    string DelegationTypeId,
    string ChildAgentIdShort,
    bool HasReport,
    string? ReportTypeId,
    string? ChildArchiveId);

/// <summary>Agent 信息 DTO（活跃/归档统一）。</summary>
public sealed record AgentInfoDto(
    string Id,
    string Role,
    int ModuleCount,
    DelegationInfoDto? Delegation,
    IReadOnlyList<SubDelegationInfoDto> SubDelegations,
    bool IsArchived,
    string? ArchiveId,
    bool HasReport,
    string? ReportTypeId,
    string? DelegationTypeId,
    IReadOnlyList<EditableModuleDto> EditableModules,
    IReadOnlyList<DeletableModuleDto> DeletableModules,
    AgentNodeState State = AgentNodeState.Idle);

// ═══════════════════════════════════════════════════════════
//  Agent 树
// ═══════════════════════════════════════════════════════════

/// <summary>Agent 树节点 DTO（递归结构，桥接层构建，VM 仅消费）。</summary>
public sealed record AgentTreeNodeDto(
    string DisplayName,
    Guid AgentId,
    string? ArchiveId,
    bool IsArchived,
    bool HasReport,
    string? ReportTypeId,
    string? DelegationTypeId,
    IReadOnlyList<AgentTreeNodeDto> Children,
    AgentNodeState State = AgentNodeState.Idle,
    ArchiveReasonKind? ArchiveReason = null,
    bool HasActiveInternalDelegation = false,
    bool IsTempAgent = false,
    bool CanStop = false,
    bool IsPaused = false);

// ═══════════════════════════════════════════════════════════
//  上下文窗口统计
// ═══════════════════════════════════════════════════════════

/// <summary>上下文窗口占用量统计 DTO（估算 token 量 + 消息数 + 工具数）。</summary>
public sealed record ContextStatsDto(int EstimatedTokens, int MessageCount, int ToolCount);
