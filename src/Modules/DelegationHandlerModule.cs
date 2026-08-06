using System.Collections.Concurrent;

namespace Orange.Ams;

/// <summary>
/// 委托处理模块——父 Agent 侧框架模块，委托后端管理容器 + 工厂入口。
/// 作为必填框架模块加入 AgentOptions，不再附执行 System（DelegationHandlerSystem 已拆解，执行逻辑下沉到后端专属 System）。
/// 持委托句柄集合 + 映射（DelegationId→Handle/BackendModule、ChildAgentId→BackendModule、ChildArchiveId→BackendModule）。
/// 嵌套委托不经此模块管理（由发起后端自管）。
/// 无委托能力的 Agent 也持有该模块（D13），委托能力是否启用由 Role 的 AllowedDelegationTypes 决定。
/// </summary>
public sealed class DelegationHandlerModule : FrameworkModuleBase
{
    // ═══════════════════════════════════════════
    //  委托后端管理容器（S4 新增）
    // ═══════════════════════════════════════════

    // ConcurrentDictionary：多线程并发读写安全（CreateBackend/UpdateChildIdMapping 写入 vs FindByChildAgentId/FindByChildArchiveId 读取）。
    // 原始 Dictionary 在 fire-and-forget 并行工具执行下存在竞态，导致 SubmitReport 随机报"未找到对应委托后端模块"。
    private readonly ConcurrentDictionary<string, DelegationHandle> _handles = new();
    private readonly ConcurrentDictionary<string, DelegationBackendModule> _backends = new();
    private readonly ConcurrentDictionary<Guid, DelegationBackendModule> _byChildAgentId = new();
    private readonly ConcurrentDictionary<string, DelegationBackendModule> _byChildArchiveId = new();

    /// <summary>
    /// 创建委托后端——经 DelegationBackendFactory 创建后端模块+句柄，记录映射。
    /// </summary>
    /// <param name="def">委托类型定义。</param>
    /// <param name="delegationJson">委托 JSON 内容。</param>
    /// <param name="layerId">委托所属 layer 标识（ADR 0027，可选）。</param>
    /// <param name="useGrill">是否启用 grill 对齐流程（默认 false）。</param>
    /// <param name="toolCallId">发起委托的工具调用 ID，用于汇报定位注入。可选。</param>
    /// <param name="skillIds">要预装到子 Agent 的 Skill ID 列表（可选）。</param>
    /// <returns>委托句柄（发起者 await ReportTask 获取汇报）。</returns>
    internal (DelegationHandle Handle, DelegationBackendModule Backend) CreateBackend(
        DelegationDefinition def, string delegationJson, string? layerId, bool useGrill = false,
        string? toolCallId = null, string[]? skillIds = null)
    {
        ArgumentNullException.ThrowIfNull(def);
        ArgumentNullException.ThrowIfNull(delegationJson);

        var (handle, backend) = DelegationBackendFactory.CreateBackend(Owner!, def, delegationJson, layerId, useGrill, toolCallId, skillIds);

        // 记录映射
        _handles[handle.DelegationId] = handle;
        _backends[handle.DelegationId] = backend;

        if (backend is SubAgentBackendModule subBackend && subBackend.ChildAgentId != Guid.Empty)
        {
            _byChildAgentId[subBackend.ChildAgentId] = backend;
        }

        return (handle, backend);
    }

    /// <summary>按子 Agent Id 查找后端模块（SubmitReport 工具使用）。</summary>
    internal DelegationBackendModule? FindByChildAgentId(Guid childAgentId)
    {
        return _byChildAgentId.TryGetValue(childAgentId, out var backend) ? backend : null;
    }

    /// <summary>按子存档 Id 查找后端模块（LoadAgentArchive 工具使用）。</summary>
    internal DelegationBackendModule? FindByChildArchiveId(string childArchiveId)
    {
        return _byChildArchiveId.TryGetValue(childArchiveId, out var backend) ? backend : null;
    }

    /// <summary>
    /// 获取所有后端模块快照（供 ListCompletedReports 工具使用）。
    /// 仅含本 agent 经 DelegationHandlerModule 发起的委托后端，不含嵌套委托后端（嵌套委托由发起后端自管）。
    /// </summary>
    public IReadOnlyList<DelegationBackendModule> GetBackends()
    {
        return _backends.Values.ToList();
    }

    /// <summary>更新 ChildAgentId 映射（SetChildArchiveId 时同步）。</summary>
    internal void UpdateChildIdMapping(Guid childAgentId, DelegationBackendModule backend)
    {
        _byChildAgentId[childAgentId] = backend;
    }

    /// <summary>更新 ChildArchiveId 映射（SetChildArchiveId 时同步）。</summary>
    internal void UpdateChildArchiveMapping(string childArchiveId, DelegationBackendModule backend)
    {
        _byChildArchiveId[childArchiveId] = backend;
    }

    /// <summary>
    /// 读档后重建全部映射--遍历 Agent 上所有 DelegationBackendModule 实例，
    /// 填充 _backends/_byChildAgentId/_byChildArchiveId。
    /// 在 ArchiveSystem.BuildAgentFromArchive 的 DeserializeModules 之后调用，
    /// 此时所有后端模块已反序列化完成（ChildAgentId/ChildArchiveId 已恢复）。
    /// </summary>
    internal void RebuildMappings(Agent agent)
    {
        foreach (var backend in agent.AllModules.OfType<DelegationBackendModule>())
        {
            _backends[backend.DelegationId] = backend;

            if (backend is SubAgentBackendModule sub && sub.ChildAgentId != Guid.Empty)
                _byChildAgentId[sub.ChildAgentId] = backend;
            else if (backend is PhasedPlanningBackendModule phase && phase.ChildAgentId != Guid.Empty)
                _byChildAgentId[phase.ChildAgentId] = backend;

            if (!string.IsNullOrEmpty(backend.ChildArchiveId))
                _byChildArchiveId[backend.ChildArchiveId] = backend;
        }
    }

    /// <summary>
    /// 查找当前 role 对应的活跃内部委托后端。
    /// 遍历 _backends.Values，筛选 InternalDelegationBackendModule，TargetRoleId == currentRoleId 且 !HasReport。
    /// 返回最后注册的（最内层 active 后端），无则 null。
    /// </summary>
    internal InternalDelegationBackendModule? FindActiveInternalBackend(string currentRoleId)
    {
        InternalDelegationBackendModule? result = null;
        foreach (var backend in _backends.Values)
        {
            if (backend is InternalDelegationBackendModule ibm
                && ibm.TargetRoleId == currentRoleId
                && !ibm.HasReport)
            {
                result = ibm;
            }
        }
        return result;
    }

    /// <summary>
    /// 检查是否有任何活跃的内部委托后端（不限 TargetRoleId）。
    /// 用于 AdvancePhase 门控：防止阶段切换与内部委托（如压缩）同时执行导致 Role/Phase 不一致。
    /// </summary>
    internal bool HasActiveInternalDelegation()
    {
        foreach (var backend in _backends.Values)
        {
            if (backend is InternalDelegationBackendModule ibm && ibm.IsActive && !ibm.HasReport)
                return true;
        }
        return false;
    }

    /// <inheritdoc />
}

