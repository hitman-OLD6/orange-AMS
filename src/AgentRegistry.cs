using System.Collections.Concurrent;

namespace Orange.Ams;

/// <summary>
/// 全局 Agent 注册表——框架级全局静态类，ConcurrentDictionary&lt;Guid, Agent&gt;。
/// Agent 创建时赋予 GUID 并注册（Agent 构造函数内），Destroy 时注销。
/// 解决多 Agent 通讯的父→子/子→父定位。注册表只存 Guid → Agent 映射，
/// 父子关系由 DelegationModule（子持父 ParentAgentId）和 DelegationBackendModule（父持子 ChildAgentId）维护。
/// </summary>
public static class AgentRegistry
{
    private static readonly ConcurrentDictionary<Guid, Agent> _agents = new();

    /// <summary>
    /// Agent 注册事件--Register 成功后触发，参数为注册的 agent。
    /// nullable + null 条件调用，未订阅时零开销零副作用。内核只触发，回调逻辑由宿主订阅注入。
    /// </summary>
    public static event Action<Agent>? AgentRegistered;

    /// <summary>
    /// Agent 注销事件--Unregister 成功后触发，参数为注销的 agentId。
    /// nullable + null 条件调用。内核只触发，回调逻辑由宿主订阅注入。
    /// </summary>
    public static event Action<Guid>? AgentUnregistered;

    /// <summary>
    /// 树刷新请求事件--子 agent 完全初始化后由 SubAgentBackendSystem 调用，桥接层订阅后重建树。
    /// 仅通知"需要重建"，无参数。内核只触发，回调逻辑由宿主订阅注入。
    /// </summary>
    public static event Action? TreeRefreshRequested;

    /// <summary>请求树刷新。由 SubAgentBackendSystem 在子 agent 完全初始化后调用。</summary>
    public static void RequestTreeRefresh() => TreeRefreshRequested?.Invoke();

    /// <summary>注册 Agent。以 agent.Id 为 key。若 key 已存在抛 InvalidOperationException（Id 冲突）。</summary>
    public static void Register(Agent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        if (!_agents.TryAdd(agent.Id, agent))
            throw new InvalidOperationException($"Agent Id 冲突: {agent.Id} 已注册");
        AgentRegistered?.Invoke(agent);
    }

    /// <summary>注销 Agent。不存在不报错。</summary>
    public static void Unregister(Guid id)
    {
        if (_agents.TryRemove(id, out _))
            AgentUnregistered?.Invoke(id);
    }

    /// <summary>按 Id 查询 Agent。找不到返回 null。</summary>
    public static Agent? Get(Guid id)
    {
        return _agents.TryGetValue(id, out var agent) ? agent : null;
    }

    /// <summary>按 Id 尝试查询 Agent。</summary>
    public static bool TryGet(Guid id, out Agent? agent)
    {
        return _agents.TryGetValue(id, out agent);
    }

    /// <summary>清空注册表（仅测试用，供测试夹具重置全局状态）。清空前对每个 agent 触发 AgentUnregistered 事件。</summary>
    public static void Clear()
    {
        foreach (var agent in _agents.Values)
            AgentUnregistered?.Invoke(agent.Id);
        _agents.Clear();
    }

    /// <summary>获取所有已注册的 Agent（供遍历，如 ReloadConfig 刷新所有活跃 agent 配置）。</summary>
    public static IReadOnlyCollection<Agent> GetAll()
    {
        return _agents.Values.ToArray();
    }
}
