using System.Text.Json.Nodes;

namespace Orange.Ams.Serialization;

/// <summary>
/// 框架级主 agent 归档索引（index.json 数据模型）。
/// 位于 <c>.ams/archives/index.json</c>，记录所有主 agent 归档的元数据摘要。
/// 框架初始化时读取，供 UI 列表展示 + Load 路径定位。
/// </summary>
public sealed class ArchiveIndex
{
    /// <summary>主 agent 归档条目列表。</summary>
    public List<MainAgentEntry> MainAgents { get; set; } = new();
}

/// <summary>
/// 主 agent 归档索引条目。
/// </summary>
public sealed class MainAgentEntry
{
    /// <summary>主 Agent ID。</summary>
    public Guid AgentId { get; set; }

    /// <summary>显示名（格式 <c>{role} ({agentIdShort})</c>）。</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>AT 标题（主 agent 经 SetAtTitle 工具设置，可空；空回退 DisplayName）。</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Agent 类型标识（RoleModule.RoleId）。</summary>
    public string AgentType { get; set; } = string.Empty;

    /// <summary>首次创建时间。</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>最后归档时间。</summary>
    public DateTimeOffset LastArchivedAt { get; set; }

    /// <summary>最新版本存档 ID（<c>{agentId}#{version}</c>）。</summary>
    public string LatestArchiveId { get; set; } = string.Empty;

    /// <summary>最新版本是否为自动存档（AutoSave 归档原因），供 UI 列表显示「自动」标识。</summary>
    public bool IsAuto { get; set; }

    /// <summary>子 Agent ID 列表（仅记录直接子 agent）。</summary>
    public List<Guid> ChildAgentIds { get; set; } = new();
}
