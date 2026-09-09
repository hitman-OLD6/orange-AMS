using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Handles;
using Orange.Ams.Serialization;

namespace Orange.Ams.Systems;

/// <summary>
/// 流程监视器 System——附着在 FlowMonitorModule 上，维护主 agent 的后代 agent 状态树。
/// 活跃节点维护持久树结构并懒拉取活跃状态；归档节点从存档 JSON 惰性构建并缓存。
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

    /// <summary>拉取完整树快照。活跃节点懒拉取空闲态（AgentFlowModule.IsFlowIdle），归档节点从缓存读取。</summary>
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

        // 第一遍：正向推导活跃父子关系（DelegationModule.ParentAgentId）。
        // 主 agent（IsMainAgent）不作任何 agent 的子节点——其槽 ParentAgentId 指向主通道委托的发起方，
        // 是"委托归属"而非"父子关系"（主 agent 只作各桥接自己的根）；否则主 agent 会误挂到别的 agent 树下，
        // 且主 agent 互投时形成环（review 第二轮严重 #1 修复）。
        foreach (var agent in allAgents)
        {
            if (agent.IsMainAgent) continue;
            var delegation = agent.GetModule<DelegationModule>();
            var parentId = delegation?.ParentAgentId ?? Guid.Empty;
            if (parentId != Guid.Empty && byId.ContainsKey(parentId))
            {
                AddToChildMap(activeChildrenMap, parentId, agent);
                assigned.Add(agent.Id);
            }
        }

        // 第二遍：反向推导活跃父子关系（AT 句柄树 TargetAgentId，委托后端服务化后不再经模块）。
        // 主通道句柄指向的目标是主 agent，同样不作子节点。
        foreach (var agent in allAgents)
        {
            foreach (var handle in agent.DelegationHandler?.GetActiveDelegationHandles() ?? Array.Empty<AgentHandle>())
            {
                if (handle.TargetAgentId is not Guid childId)
                    continue;
                if (byId.TryGetValue(childId, out var child) && !assigned.Contains(childId) && !child.IsMainAgent)
                {
                    AddToChildMap(activeChildrenMap, agent.Id, child);
                    assigned.Add(childId);
                }
            }
        }

        // 第三遍：以 Owner（本桥接的主 agent）为唯一根——多 AT 下各桥接只产出自己的子树（S2）
        var ownerRoot = allAgents.FirstOrDefault(a => a.Id == Owner.Id);
        _activeRoots = ownerRoot is not null
            ? new List<MonitorNode> { BuildActiveNode(ownerRoot, activeChildrenMap, depth: 0) }
            : new List<MonitorNode>();
    }

    private MonitorNode BuildActiveNode(Agent agent, Dictionary<Guid, List<Agent>> childrenMap, int depth, HashSet<Guid>? visited = null)
    {
        // 环防护 + 深度上限（review 第二轮严重 #1 修复）：防御性兜底，防止异常数据成环导致无限递归栈溢出
        visited ??= new HashSet<Guid>();
        if (!visited.Add(agent.Id) || depth > 100)
            return new MonitorNode { AgentId = agent.Id, IsArchived = false, DisplayName = "(循环引用)" };

        var role = agent.Role?.RoleId ?? "Unknown";
        // AT 标题（主 agent 经 SetAtTitle 设置；子 agent 无 AtTitleModule，回退派生名）
        var title = agent.GetModule<AtTitleModule>()?.Title;
        var displayName = !string.IsNullOrEmpty(title)
            ? title!
            : $"{role} ({agent.Id.ToString("N")[..8]})";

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
                var childNode = BuildActiveNode(child, childrenMap, depth + 1, visited);
                childNode.Parent = node;
                node.Children.Add(childNode);
            }
        }

        // 添加归档子节点（仅当子 agent 已不在 Registry 时，避免活跃+归档重复）——经归档管理器句柄元数据
        var archiveManager = agent.AgentTask?.ArchiveManager;
        if (archiveManager is not null)
        {
            var metadata = archiveManager.GetChildren(agent.MainHandle?.HandleId ?? "");
            foreach (var meta in metadata)
            {
                // 子 agent 仍在 Registry -> 作为活跃子节点显示（已在上面处理），跳过归档版本
                if (meta.TargetAgentId is Guid childId && AgentRegistry.Get(childId) is not null)
                    continue;

                if (meta.ChildArchiveId is not null && !string.IsNullOrEmpty(meta.ChildArchiveId))
                {
                    if (!_archivedCache.TryGetValue(meta.ChildArchiveId, out var archivedNode))
                    {
                        archivedNode = BuildArchivedNodeFromArchive(meta.ChildArchiveId,
                            meta.Purpose, meta.DelegationTypeId, false, null, depth: 0);
                        if (archivedNode is not null)
                            _archivedCache[meta.ChildArchiveId] = archivedNode;
                    }
                    if (archivedNode is not null)
                    {
                        archivedNode.Parent = node;
                        node.Children.Add(archivedNode);
                    }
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
        // 从归档管理器句柄元数据查找归档元数据
        foreach (var agent in AgentRegistry.GetAll())
        {
            var archiveManager = agent.AgentTask?.ArchiveManager;
            if (archiveManager is null)
                continue;
            var meta = archiveManager.AllMetadata().FirstOrDefault(m => m.ChildArchiveId == archiveId);
            if (meta is not null)
            {
                var node = BuildArchivedNodeFromArchive(archiveId, meta.Purpose,
                    meta.DelegationTypeId, false, null, depth: 0);
                if (node is not null)
                    _archivedCache[archiveId] = node;
                return;
            }
        }
    }

    private string? FindArchiveIdForDiscoveredChild(Guid agentId)
    {
        // 当 agent 被注销时，从归档管理器句柄元数据查找对应 ChildArchiveId
        foreach (var agent in AgentRegistry.GetAll())
        {
            var archiveManager = agent.AgentTask?.ArchiveManager;
            if (archiveManager is null)
                continue;
            var meta = archiveManager.AllMetadata().FirstOrDefault(
                m => m.TargetAgentId == agentId && !string.IsNullOrEmpty(m.ChildArchiveId));
            if (meta is not null)
                return meta.ChildArchiveId;
        }
        return null;
    }

    /// <summary>从存档 JSON 递归构建归档节点（读 HandleMetadata 条目找孙节点 + DelegationModule 读汇报状态）。</summary>
    private MonitorNode? BuildArchivedNodeFromArchive(
        string archiveId, string? purpose, string? delegationTypeId,
        bool hasReport, string? reportTypeId, int depth)
    {
        if (depth > 100) return null; // 防异常深度

        var label = purpose ?? delegationTypeId ?? "Unknown";
        var displayName = $"{label} [归档] ({ExtractAgentIdShort(archiveId)})";

        var node = new MonitorNode
        {
            AgentId = Guid.Empty,
            ArchiveId = archiveId,
            IsArchived = true,
            DisplayName = displayName,
            HasReport = hasReport,
            ReportTypeId = reportTypeId,
            DelegationTypeId = delegationTypeId,
            BoundRoleId = purpose,
        };

        // 递归构建归档孙节点（服务化后：读 HandleMetadata 条目找孙句柄元数据 + DelegationModule 读汇报状态）
        try
        {
            var data = Owner.Archive?.Store.Load(archiveId);
            if (data is not null)
            {
                var modulesArray = data.GetArray("modules");
                if (modulesArray is not null)
                {
                    // 读当前存档的 DelegationModule 汇报状态（覆盖传入，汇报权威在子 agent DelegationModule）
                    foreach (var item in modulesArray)
                    {
                        if (item is not JsonObject dmObj) continue;
                        if (dmObj.GetNullableString("typeName") != "DelegationModule") continue;
                        var dmData = dmObj.GetObject("data");
                        if (dmData is null) continue;
                        node.HasReport = dmData.GetBool("hasReport");
                        node.ReportTypeId = dmData.GetNullableString("reportTypeId");
                        break;
                    }

                    // 读当前存档的 HandleMetadata 条目（孙句柄元数据）
                    foreach (var item in modulesArray)
                    {
                        if (item is not JsonObject moduleObj) continue;
                        if (moduleObj.GetNullableString("typeName") != ArchiveSystem.HandleMetadataTypeName) continue;

                        var moduleData = moduleObj.GetObject("data");
                        if (moduleData is null) continue;
                        var metadataArr = moduleData.GetArray("metadata");
                        if (metadataArr is null) continue;

                        foreach (var metaItem in metadataArr)
                        {
                            if (metaItem is not JsonObject metaObj) continue;
                            var childArchiveId = metaObj.GetNullableString("childArchiveId");
                            if (string.IsNullOrEmpty(childArchiveId)) continue;

                            var grandPurpose = metaObj.GetNullableString("purpose");
                            var grandDelegationTypeId = metaObj.GetNullableString("delegationTypeId") ?? "";

                            var grandNode = BuildArchivedNodeFromArchive(
                                childArchiveId, grandPurpose, grandDelegationTypeId, false, null, depth + 1);
                            if (grandNode is not null)
                            {
                                grandNode.Parent = node;
                                node.Children.Add(grandNode);
                            }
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
    //  快照构建（懒拉取活跃状态）
    // ═══════════════════════════════════════════════════════════

    private MonitorNode BuildSnapshotNode(MonitorNode source, HashSet<string> visitedArchiveIds)
    {
        // 归档节点防循环
        if (source.IsArchived && source.ArchiveId is not null)
        {
            if (!visitedArchiveIds.Add(source.ArchiveId))
                return source; // 已访问，直接返回（不递归，子节点已构建）
        }

        // 活跃节点：懒拉取活跃状态
        var snapshot = source.Clone();
        snapshot.HasActiveInternalDelegation = source.HasActiveInternalDelegation;
        if (!source.IsArchived && source.AgentId != Guid.Empty)
        {
            snapshot.IsActive = PullIsActive(source.AgentId);
            snapshot.IsWaitingHandles = PullIsWaitingHandles(source.AgentId);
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

    private bool? PullIsActive(Guid agentId)
    {
        var agent = AgentRegistry.Get(agentId);
        if (agent?.AgentFlow is null) return null;
        return !agent.AgentFlow.IsFlowIdle;
    }

    private bool? PullIsWaitingHandles(Guid agentId)
    {
        var agent = AgentRegistry.Get(agentId);
        if (agent?.AgentFlow is null) return null;
        return agent.AgentFlow.IsWaitingHandles;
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
/// 活跃节点从 RunFlowSystem 懒拉取活跃状态；归档节点 IsActive=null, IsArchived=true。
/// 桥接层遍历此树并转换为 UI DTO（<see cref="UI.Signals.AgentTreeNodeDto"/>）。
/// </summary>
internal sealed class MonitorNode
{
    public Guid AgentId { get; init; }
    public string? ArchiveId { get; init; }
    public bool IsArchived { get; init; }
    public string DisplayName { get; init; } = "Unknown";

    /// <summary>懒拉取的活跃状态。活跃节点非 null（true=活跃，false=空闲），归档节点始终 null。</summary>
    public bool? IsActive { get; set; }

    /// <summary>懒拉取的等待句柄状态。当前步骤为 WaitHandlesStep 时 true；归档节点 null。</summary>
    public bool? IsWaitingHandles { get; set; }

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
    public bool HasReport { get; set; }
    public string? ReportTypeId { get; set; }
    public string? DelegationTypeId { get; init; }
    public string? BoundRoleId { get; init; }

    /// <summary>浅拷贝（不含 parent/children）。</summary>
    public MonitorNode Clone() => new()
    {
        AgentId = AgentId,
        ArchiveId = ArchiveId,
        IsArchived = IsArchived,
        DisplayName = DisplayName,
        IsActive = IsActive,
        IsWaitingHandles = IsWaitingHandles,
        HasReport = HasReport,
        ReportTypeId = ReportTypeId,
        DelegationTypeId = DelegationTypeId,
        BoundRoleId = BoundRoleId,
    };
}
