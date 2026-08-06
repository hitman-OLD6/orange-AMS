namespace Orange.Ams.Serialization;

/// <summary>
/// 主 agent 级子 agent 树元数据（meta.json 数据模型）。
/// 位于 <c>.ams/archives/{mainAgentId}/meta.json</c>，记录该主 agent 下所有后代 agent 的树结构 + 路径映射。
/// 供 <see cref="IArchiveStore.Load(string)"/> 定位子 agent 存档文件路径。
/// </summary>
public sealed class ArchiveMeta
{
    /// <summary>主 Agent ID。</summary>
    public Guid MainAgentId { get; set; }

    /// <summary>主 Agent 最新版本存档 ID。</summary>
    public string LatestArchiveId { get; set; } = string.Empty;

    /// <summary>子 agent 树（递归结构）。</summary>
    public List<MetaChildEntry> Children { get; set; } = new();
}

/// <summary>
/// meta.json 中的子 agent 条目（递归结构）。
/// </summary>
public sealed class MetaChildEntry
{
    /// <summary>子 Agent ID。</summary>
    public Guid AgentId { get; set; }

    /// <summary>
    /// 相对于主 agent 目录的存档路径（如 <c>children/{subId}</c>，孙为 <c>children/{subId}/children/{subSubId}</c>）。
    /// </summary>
    public string RelativePath { get; set; } = string.Empty;

    /// <summary>该子 Agent 最新版本存档 ID。</summary>
    public string LatestArchiveId { get; set; } = string.Empty;

    /// <summary>孙 agent 列表（递归）。</summary>
    public List<MetaChildEntry> Children { get; set; } = new();
}
