namespace Orange.Ams.Handles;

/// <summary>
/// 句柄树快照（QB2-a 裁定）——纯 DTO 递归树：根 = 本管理器；节点 = 句柄快照。
/// agent 句柄（TargetAgentId 非空）指向的子 agent 管理器经 AgentRegistry 递归展开为子树。
/// 供诊断/测试/树快照 API 使用；控制操作不遍历句柄树（R5），快照为只读诊断视图。
/// </summary>
public sealed class HandleTreeSnapshot
{
    /// <summary>本管理器所属 Agent Id。</summary>
    public Guid AgentId { get; }

    /// <summary>本管理器持有的句柄快照（句柄树以句柄为有向边、管理器为节点）。</summary>
    public IReadOnlyList<HandleNodeSnapshot> Handles { get; }

    /// <summary>子 Agent 管理器子树（由 agent 句柄的 TargetAgentId 递归展开）。</summary>
    public IReadOnlyList<HandleTreeSnapshot> Children { get; }

    public HandleTreeSnapshot(
        Guid agentId,
        IReadOnlyList<HandleNodeSnapshot> handles,
        IReadOnlyList<HandleTreeSnapshot> children)
    {
        AgentId = agentId;
        Handles = handles ?? Array.Empty<HandleNodeSnapshot>();
        Children = children ?? Array.Empty<HandleTreeSnapshot>();
    }
}

/// <summary>句柄树快照中的单个句柄节点。</summary>
public sealed class HandleNodeSnapshot
{
    /// <summary>句柄唯一标识。</summary>
    public string HandleId { get; }

    /// <summary>句柄运行时类型名（ToolHandle / AgentHandle 等）。</summary>
    public string HandleType { get; }

    /// <summary>句柄状态。</summary>
    public HandleState State { get; }

    /// <summary>句柄指向的子 Agent Id（agent 句柄非空，tool 句柄 null）。</summary>
    public Guid? TargetAgentId { get; }

    /// <summary>句柄创建时刻。</summary>
    public DateTime CreatedAt { get; }

    public HandleNodeSnapshot(string handleId, string handleType, HandleState state, Guid? targetAgentId, DateTime createdAt)
    {
        HandleId = handleId;
        HandleType = handleType;
        State = state;
        TargetAgentId = targetAgentId;
        CreatedAt = createdAt;
    }
}
