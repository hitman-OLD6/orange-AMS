using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Serialization;

namespace Orange.Ams.Systems;

/// <summary>
/// 流程监视器 System——附着在 FlowMonitorModule 上，维护主 agent 的后代 agent 状态树。
/// 活跃节点维护持久树结构并懒拉取 FlowState；归档节点从存档 JSON 惰性构建并缓存。
/// 桥接层通过 GetTreeSnapshot() 拉取全树快照，转换为 UI DTO。
/// </summary>
internal sealed class FlowMonitorSystem : SystemBase
{
    /// <summary>活跃 agent 根节点列表（AgentRegistry 事件时重建）。</summary>
    private List<MonitorNode> _activeRoots = new();

    /// <summary>归档子树缓存（archiveId -> 归档子树根节点，不可变，惰性构建）。</summary>
    private readonly Dictionary<string, MonitorNode> _archivedCache = new();

    /// <summary>AgentRegistry 事件是否已注册。</summary>
    private bool _registryHandlersRegistered;

    internal FlowMonitorSystem(FlowMonitorModule host, Agent owner) : base(host, owner) { }

    // ═══════════════════════════════════════════════════════════
    //  公开 API
    // ═══════════════════════════════════════════════════════════

    /// <summary>拉取完整树快照。活跃节点懒拉取 FlowState，归档节点从缓存读取。</summary>
    internal IReadOnlyList<MonitorNode> GetTreeSnapshot()
    {
        // 确保结构是最新的
        EnsureActiveTreeBuilt();

        // 构建快照：遍历活跃根节点，递归展开子节点（含归档子树）
        var result = new List<MonitorNode>();
        var visitedArchiveIds = new HashSet<string>();
        foreach (var root in _activeRoots)
        {
            result.Add(BuildSnapshotNode(root, visitedArchiveIds));
        }
        return result;
    }

    // ═══════════════════════════════════════════════════════════
    //  生命周期
    // ═══════════════════════════════════════════════════════════

    /// <summary>注册 AgentRegistry 事件 + 初始化活跃树。</summary>
    internal void Initialize()
    {
        if (!_registryHandlersRegistered)
        {
            AgentRegistry.AgentRegistered += OnAgentRegistered;
            AgentRegistry.AgentUnregistered += OnAgentUnregistered;
            AgentRegistry.TreeRefreshRequested += OnTreeRefreshRequested;
            _registryHandlersRegistered = true;
        }
        RebuildActiveTree();
    }

    /// <summary>清理：取消订阅 AgentRegistry 事件。</summary>
    internal void Cleanup()
    {
        if (_registryHandlersRegistered)
        {
            AgentRegistry.AgentRegistered -= OnAgentRegistered;
            AgentRegistry.AgentUnregistered -= OnAgentUnregistered;
            AgentRegistry.TreeRefreshRequested -= OnTreeRefreshRequested;
            _registryHandlersRegistered = false;
        }
    }

    // ═══════════════════════════════════════════════════════════
    //  AgentRegistry 事件处理
    // ═══════════════════════════════════════════════════════════

    private void OnAgentRegistered(Agent agent) => RebuildActiveTree();

    private void OnAgentUnregistered(Guid agentId)
    {
        // 判断是否为归档（通过父 agent 的 SubAgentBackendModule 查找 ChildArchiveId）
        var archiveId = FindArchiveIdForDiscoveredChild(agentId);
        if (archiveId is not null && !_archivedCache.ContainsKey(archiveId))
        {
            // 惰性构建并缓存归档子树
            TryCacheArchivedSubtree(archiveId);
        }
        RebuildActiveTree();
    }

    private void OnTreeRefreshRequested() => RebuildActiveTree();

    // ═══════════════════════════════════════════════════════════
    //  活跃树构建（从 AgentRegistry + DelegationModule + SubAgentBackendModule）
    // ═══════════════════════════════════════════════════════════

    private void EnsureActiveTreeBuilt()
    {
        if (_activeRoots.Count == 0)
            RebuildActiveTree();
    }

    private void RebuildActiveTree()
    {
        var allAgents = AgentRegistry.GetAll();
        var byId = allAgents.ToDictionary(a => a.Id);
        var activeChildrenMap = new Dictionary<Guid, List<Agent>>();
        var assigned = new HashSet<Guid>();

        // 第一遍：正向推导活跃父子关系（DelegationModule.ParentAgentId）
        foreach (var agent in allAgents)
        {
            var delegation = agent.GetModule<DelegationModule>();
            var parentId = delegation?.ParentAgentId ?? Guid.Empty;
            if (parentId != Guid.Empty && byId.ContainsKey(parentId))
            {
                AddToChildMap(activeChildrenMap, parentId, agent);
                assigned.Add(agent.Id);
            }
        }

        // 第二遍：反向推导活跃父子关系（SubAgentBackendModule.ChildAgentId）
        foreach (var agent in allAgents)
        {
            foreach (var backend in agent.GetModules<SubAgentBackendModule>())
            {
                var childId = backend.ChildAgentId;
                if (childId != Guid.Empty && byId.TryGetValue(childId, out var child) && !assigned.Contains(childId))
                {
                    AddToChildMap(activeChildrenMap, agent.Id, child);
                    assigned.Add(childId);
                }
            }
        }

        // 第三遍：未分配的活跃 agent 作为根节点
        var roots = allAgents.Where(a => !assigned.Contains(a.Id)).ToList();

        // 构建 MonitorNode 树
        _activeRoots = roots.Select(r => BuildActiveNode(r, activeChildrenMap, depth: 0)).ToList();
    }

    private MonitorNode BuildActiveNode(Agent agent, Dictionary<Guid, List<Agent>> childrenMap, int depth)
    {
        var role = agent.Role?.RoleId ?? "Unknown";
        var displayName = $"{role} ({agent.Id.ToString("N")[..8]})";

        var node = new MonitorNode
        {
            AgentId = agent.Id,
            IsArchived = false,
            DisplayName = displayName,
            HasActiveInternalDelegation = agent.GetModule<DelegationHandlerModule>()?.HasActiveInternalDelegation() ?? false,
        };

        if (childrenMap.TryGetValue(agent.Id, out var activeChildren))
        {
            foreach (var child in activeChildren)
            {
                var childNode = BuildActiveNode(child, childrenMap, depth + 1);
                childNode.Parent = node;
                node.Children.Add(childNode);
            }
        }

        // 添加归档子节点（仅当子 agent 已不在 Registry 时，避免活跃+归档重复）
        foreach (var backend in agent.GetModules<SubAgentBackendModule>())
        {
            // 子 agent 仍在 Registry -> 作为活跃子节点显示（已在上面处理），跳过归档版本
            if (backend.ChildAgentId != Guid.Empty && AgentRegistry.Get(backend.ChildAgentId) is not null)
                continue;

            if (backend.ChildArchiveId is not null && !string.IsNullOrEmpty(backend.ChildArchiveId))
            {
                // 惰性构建缓存
                if (!_archivedCache.TryGetValue(backend.ChildArchiveId, out var archivedNode))
                {
                    archivedNode = BuildArchivedNodeFromArchive(backend.ChildArchiveId, backend.BoundRoleId,
                        backend.DelegationTypeId, backend.HasReport, backend.ReportTypeId, depth: 0);
                    if (archivedNode is not null)
                        _archivedCache[backend.ChildArchiveId] = archivedNode;
                }
                if (archivedNode is not null)
                {
                    archivedNode.Parent = node;
                    node.Children.Add(archivedNode);
                }
            }
        }

        return node;
    }

    // ═══════════════════════════════════════════════════════════
    //  归档子树构建（从存档 JSON，惰性缓存）
    // ═══════════════════════════════════════════════════════════

    private void TryCacheArchivedSubtree(string archiveId)
    {
        if (_archivedCache.ContainsKey(archiveId)) return;
        // 从父 agent 的 SubAgentBackendModule 查找归档元数据
        foreach (var agent in AgentRegistry.GetAll())
        {
            foreach (var backend in agent.GetModules<SubAgentBackendModule>())
            {
                if (backend.ChildArchiveId == archiveId)
                {
                    var node = BuildArchivedNodeFromArchive(archiveId, backend.BoundRoleId,
                        backend.DelegationTypeId, backend.HasReport, backend.ReportTypeId, depth: 0);
                    if (node is not null)
                        _archivedCache[archiveId] = node;
                    return;
                }
            }
        }
    }

    private string? FindArchiveIdForDiscoveredChild(Guid agentId)
    {
        // 当 agent 被注销时，从所有活跃 agent 的 SubAgentBackendModule 查找对应 ChildArchiveId
        foreach (var agent in AgentRegistry.GetAll())
        {
            foreach (var backend in agent.GetModules<SubAgentBackendModule>())
            {
                if (backend.ChildAgentId == agentId && !string.IsNullOrEmpty(backend.ChildArchiveId))
                    return backend.ChildArchiveId;
            }
        }
        return null;
    }

    /// <summary>从存档 JSON 递归构建归档节点。</summary>
    private MonitorNode? BuildArchivedNodeFromArchive(
        string archiveId, string boundRoleId, string delegationTypeId,
        bool hasReport, string? reportTypeId, int depth)
    {
        if (depth > 100) return null; // 防异常深度

        var displayName = $"{boundRoleId} [归档] ({ExtractAgentIdShort(archiveId)})";

        var node = new MonitorNode
        {
            AgentId = Guid.Empty,
            ArchiveId = archiveId,
            IsArchived = true,
            DisplayName = displayName,
            HasReport = hasReport,
            ReportTypeId = reportTypeId,
            DelegationTypeId = delegationTypeId,
            BoundRoleId = boundRoleId,
        };

        // 递归构建归档孙节点
        try
        {
            var data = Owner.Archive?.Store.Load(archiveId);
            if (data is not null)
            {
                var modulesArray = data.GetArray("modules");
                if (modulesArray is not null)
                {
                    foreach (var item in modulesArray)
                    {
                        if (item is not JsonObject moduleObj) continue;
                        var typeName = moduleObj.GetNullableString("typeName");
                        if (typeName != "SubAgentBackendModule") continue;

                        var moduleData = moduleObj.GetObject("data");
                        if (moduleData is null) continue;

                        var childArchiveId = moduleData.GetNullableString("childArchiveId");
                        if (string.IsNullOrEmpty(childArchiveId)) continue;

                        var grandBoundRoleId = moduleData.GetNullableString("boundRoleId") ?? "Unknown";
                        var grandDelegationTypeId = moduleData.GetNullableString("delegationTypeId") ?? "";
                        var grandHasReport = moduleData.TryGetPropertyValue("hasReport", out var hr) && hr?.GetValue<bool>() == true;
                        var grandReportTypeId = moduleData.GetNullableString("reportTypeId");

                        var grandNode = BuildArchivedNodeFromArchive(
                            childArchiveId, grandBoundRoleId, grandDelegationTypeId,
                            grandHasReport, grandReportTypeId, depth + 1);
                        if (grandNode is not null)
                        {
                            grandNode.Parent = node;
                            node.Children.Add(grandNode);
                        }
                    }
                }
            }
        }
        catch
        {
            // 存档读取失败不阻塞树构建
        }

        return node;
    }

    private static string ExtractAgentIdShort(string archiveId)
    {
        var hashIndex = archiveId.IndexOf('#');
        var idPart = hashIndex > 0 ? archiveId[..hashIndex] : archiveId;
        return idPart.Length >= 8 ? idPart[..8] : idPart;
    }

    // ═══════════════════════════════════════════════════════════
    //  快照构建（懒拉取 FlowState）
    // ═══════════════════════════════════════════════════════════

    private MonitorNode BuildSnapshotNode(MonitorNode source, HashSet<string> visitedArchiveIds)
    {
        // 归档节点防循环
        if (source.IsArchived && source.ArchiveId is not null)
        {
            if (!visitedArchiveIds.Add(source.ArchiveId))
                return source; // 已访问，直接返回（不递归，子节点已构建）
        }

        // 活跃节点：懒拉取 FlowState
        var snapshot = source.Clone();
        snapshot.HasActiveInternalDelegation = source.HasActiveInternalDelegation;
        if (!source.IsArchived && source.AgentId != Guid.Empty)
        {
            snapshot.FlowState = PullFlowState(source.AgentId);
        }

        // 递归构建子节点
        snapshot.Children.Clear();
        foreach (var child in source.Children)
        {
            var childSnapshot = BuildSnapshotNode(child, visitedArchiveIds);
            childSnapshot.Parent = snapshot;
            snapshot.Children.Add(childSnapshot);
        }

        return snapshot;
    }

    private FlowState? PullFlowState(Guid agentId)
    {
        var agent = AgentRegistry.Get(agentId);
        return agent?.AgentFlow?.FlowState;
    }

    // ═══════════════════════════════════════════════════════════
    //  辅助方法
    // ═══════════════════════════════════════════════════════════

    private static void AddToChildMap(Dictionary<Guid, List<Agent>> map, Guid parentId, Agent child)
    {
        if (!map.TryGetValue(parentId, out var list))
        {
            list = new List<Agent>();
            map[parentId] = list;
        }
        list.Add(child);
    }
}

/// <summary>
/// 流程监视器树节点（内核侧，内部类型）。
/// 活跃节点从 RunFlowSystem 懒拉取 FlowState；归档节点 FlowState=null, IsArchived=true。
/// 桥接层遍历此树并转换为 UI DTO（<see cref="UI.Signals.AgentTreeNodeDto"/>）。
/// </summary>
internal sealed class MonitorNode
{
    public Guid AgentId { get; init; }
    public string? ArchiveId { get; init; }
    public bool IsArchived { get; init; }
    public string DisplayName { get; init; } = "Unknown";

    /// <summary>懒拉取的流程状态。活跃节点非 null，归档节点始终 null。</summary>
    public FlowState? FlowState { get; set; }

    /// <summary>
    /// 是否有活跃的内部委托（InternalDelegationBackendModule.IsActive && !HasReport）。
    /// 内部委托不创建子 agent，无法通过 Children 检测，需从 DelegationHandlerModule 直接查询。
    /// 供 UI 侧 CanInterrupt 静态分析使用。
    /// </summary>
    public bool HasActiveInternalDelegation { get; set; }

    /// <summary>父节点引用（双向链接）。根节点为 null。</summary>
    public MonitorNode? Parent { get; set; }

    /// <summary>子节点列表。</summary>
    public List<MonitorNode> Children { get; set; } = new();

    // 归档元数据（仅归档节点有效）
    public bool HasReport { get; init; }
    public string? ReportTypeId { get; init; }
    public string? DelegationTypeId { get; init; }
    public string? BoundRoleId { get; init; }

    /// <summary>浅拷贝（不含 parent/children）。</summary>
    public MonitorNode Clone() => new()
    {
        AgentId = AgentId,
        ArchiveId = ArchiveId,
        IsArchived = IsArchived,
        DisplayName = DisplayName,
        FlowState = FlowState,
        HasReport = HasReport,
        ReportTypeId = ReportTypeId,
        DelegationTypeId = DelegationTypeId,
        BoundRoleId = BoundRoleId,
    };
}
