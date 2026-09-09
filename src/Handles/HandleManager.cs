// 句柄管理器（HandleManager）已废弃（I7 裁定：句柄管理迁移到 AgentTask，运行时句柄树由句柄树字典承载）。
// 本文件内容 #if false 屏蔽，仅作历史参考（回看原实现可查阅 git 历史）。
#if false
using System.Collections.Concurrent;

using Orange.Ams.Context;
using Orange.Ams.Tools;

namespace Orange.Ams.Handles;

/// <summary>
/// 句柄管理器（Handle Manager）——agent 内全部句柄（tool + agent）的统一注册地。
/// 每个 agent 一个，由 HandleManagerModule 持有，Agent 经模块访问。
/// 取代 DelegationHandlerModule 的委托句柄映射职责（Q1b/Q10a）。
/// 并发模型（QB4-a 裁定）：单个 ConcurrentDictionary&lt;string, Handle&gt; 主索引，
/// 枚举/按类型/layer 查询 LINQ 派生——fire-and-forget 并行工具执行下安全，与既有模块并发策略一致。
/// 句柄局部合法性判定（Q12）：控制操作不遍历句柄树，只凭本管理器状态判定；句柄经 <see cref="Validate"/> 验证，非法 fail-fast。
/// </summary>
public sealed class HandleManager : IHandleManager
{
    private readonly ConcurrentDictionary<string, Handle> _handles = new(StringComparer.Ordinal);

    /// <summary>
    /// 子 agent 句柄归档元数据（S2/IQ4）——与存活句柄 <see cref="_handles"/> 分离。
    /// 键 = 子 agent 句柄 HandleId；句柄销毁不删除（元数据独立持久，读档重建依据）。
    /// </summary>
    private readonly ConcurrentDictionary<string, AgentArchiveMetadata> _archiveMetadata = new(StringComparer.Ordinal);

    /// <summary>本 agent 自身最近一次空闲态快照（发请求前预记录，供可归档运行态回退；单槽，无多版本需求）。</summary>
    private AgentArchiveMetadata? _lastIdleSnapshot;

    /// <summary>句柄总数。</summary>
    public int Count => _handles.Count;

    /// <summary>归档元数据条数（诊断/测试用途）。</summary>
    public int ArchiveCount => _archiveMetadata.Count;

    /// <summary>所属 Agent Id（internal，Agent 构造时注入）。</summary>
    internal Guid AgentId { get; set; }

    /// <summary>所属 Agent 实例（internal，Agent 构造时注入；Register 时注入到 AgentHandle 供归档分流空闲判定）。</summary>
    internal Agent? Owner { get; set; }

    // ═══════════════════════════════════════════
    //  申请 API（Q6a/R6 裁定：管理器申请 API 返回 (ToolHandle, Task&lt;ToolResult&gt;) 对）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 申请未初始化 tool 句柄（双层初始化阶段 1：申请 + 数据填充，不建 CTS/不注入超时）。
    /// 返回句柄 + TCS 对（TCS 独立承载——句柄销毁后仍可 await 结果）。
    /// 申请方（ReplyParseSystem/RestorePendingAsync）随后经 RegisterToolCall 注册，流程激活由 ExecuteHandleAsync 完成。
    /// </summary>
    /// <param name="toolCallId">工具调用 ID。</param>
    /// <param name="functionName">函数名。</param>
    /// <param name="argumentsJson">参数 JSON。</param>
    /// <param name="ownerEntry">所属 ParseResultEntry。</param>
    /// <param name="timeout">超时配置声明值（Initialize 时注入）。</param>
    /// <param name="layer">归属 layer（可选）。</param>
    /// <param name="parentToken">父级取消令牌（可选，Initialize 时链接，保留请求级/委托级取消链路）。</param>
    public (ToolCallHandle Handle, Task<ToolResult> ResultTask) CreateToolHandle(
        string toolCallId,
        string functionName,
        string argumentsJson,
        ParseResultEntry ownerEntry,
        TimeSpan timeout,
        string? layer = null,
        CancellationToken parentToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolCallId);
        ArgumentException.ThrowIfNullOrWhiteSpace(functionName);
        ArgumentNullException.ThrowIfNull(ownerEntry);

        var handle = new ToolCallHandle(toolCallId, functionName, argumentsJson, ownerEntry, timeout, layer, parentToken);
        return (handle, handle.Tcs.Task);
    }

    // ═══════════════════════════════════════════
    //  注册 / 注销
    // ═══════════════════════════════════════════

    /// <summary>注册句柄。id 冲突抛 InvalidOperationException（句柄树单父语义，重复注册属异常）。</summary>
    public void Register(Handle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (!_handles.TryAdd(handle.HandleId, handle))
            throw new InvalidOperationException($"句柄 '{handle.HandleId}' 已在管理器注册（重复注册/多父异常）");
        handle.Manager = this;
        // S4：注入所属 Agent 引用到 AgentHandle（归档分流空闲判定；根句柄由宿主持有不入管理器，经 RunAsync 注入）
        if (handle is AgentHandle agentHandle)
            agentHandle.SetOwner(Owner);
    }

    /// <summary>注销句柄（按 id）。不存在返回 false（幂等）。</summary>
    public bool Unregister(string handleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(handleId);
        if (_handles.TryRemove(handleId, out var handle))
        {
            handle.Manager = null;
            return true;
        }
        return false;
    }

    /// <summary>注销句柄（按实例）。不存在返回 false（幂等）。</summary>
    public bool Unregister(Handle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        return Unregister(handle.HandleId);
    }

    // ═══════════════════════════════════════════
    //  查询 / 枚举
    // ═══════════════════════════════════════════

    /// <summary>按 id 查询句柄。找不到返回 null。</summary>
    public Handle? TryGet(string handleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(handleId);
        return _handles.TryGetValue(handleId, out var handle) ? handle : null;
    }

    /// <summary>枚举全部存活句柄（快照，安全遍历）。</summary>
    public IReadOnlyList<Handle> Enumerate()
    {
        return _handles.Values.ToList().AsReadOnly();
    }

    /// <summary>按类型枚举句柄（LINQ 派生，QB4-a）。</summary>
    public IReadOnlyList<T> Enumerate<T>() where T : Handle
    {
        return _handles.Values.OfType<T>().ToList().AsReadOnly();
    }

    // ═══════════════════════════════════════════
    //  句柄局部合法性判定（Q12/R5）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 验证句柄执行指定控制操作的合法性，非法抛 InvalidOperationException（fail-fast）。
    /// 只访问本管理器状态，不遍历句柄树。跨句柄约束清单（B3）后续填充。
    /// 状态表（IQ3）：Start→仅 Uninitialized；Prestop→Initialized/Running/Suspended；Stop→任意已注册状态（含 Uninitialized——Q3：tool 未初始化归档合法）。
    /// </summary>
    public void Validate(Handle handle, HandleControlOperation op)
    {
        ArgumentNullException.ThrowIfNull(handle);

        // 基础校验：句柄必须注册于本管理器
        if (!_handles.ContainsKey(handle.HandleId))
            throw new InvalidOperationException($"句柄 '{handle.HandleId}' 未注册于本管理器，无法执行 {op}");

        // 状态组合合法性（基础约束；跨句柄约束清单后续填充）
        switch (op)
        {
            case HandleControlOperation.Start:
                if (handle.State != HandleState.Uninitialized)
                    throw new InvalidOperationException(
                        $"句柄 '{handle.HandleId}' 状态为 {handle.State}，无法 Start（仅未初始化可 Start）");
                break;
            case HandleControlOperation.Prestop:
                if (handle.State is not (HandleState.Initialized or HandleState.Running or HandleState.Suspended))
                    throw new InvalidOperationException(
                        $"句柄 '{handle.HandleId}' 状态为 {handle.State}，无法执行 {op}（未初始化/已销毁不可异步中断）");
                break;
            case HandleControlOperation.Stop:
                // 任意已注册状态均可 Stop（含 Uninitialized——Q3：tool 未初始化归档 = 存元数据 + 抛弃）
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(op), op, "未知控制操作");
        }
    }

    // ═══════════════════════════════════════════
    //  归档元数据（S2/IQ4：agent 句柄元数据 + 空闲态预记录）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 记录 agent 句柄归档元数据（agent 句柄 Archive() 时调用）。
    /// 键 = agent 句柄 HandleId；重复写入覆盖（幂等）。
    /// </summary>
    public void RecordArchive(AgentHandle handle, AgentArchiveMetadata meta)
    {
        ArgumentNullException.ThrowIfNull(handle);
        RecordArchiveByHandleId(meta with { HandleId = handle.HandleId });
    }

    /// <summary>
    /// 记录归档元数据（按 HandleId；读档还原/句柄销毁后重建使用——句柄是运行时对象，读档无实例）。
    /// </summary>
    public void RecordArchiveByHandleId(AgentArchiveMetadata meta)
    {
        ArgumentNullException.ThrowIfNull(meta);
        _archiveMetadata[meta.HandleId] = meta;
    }

    /// <summary>按句柄 id 查询归档元数据（读档重建）。找不到返回 null。</summary>
    public AgentArchiveMetadata? TryGetArchive(string handleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(handleId);
        return _archiveMetadata.TryGetValue(handleId, out var meta) ? meta : null;
    }

    /// <summary>枚举全部归档元数据（读档遍历重建子 agent 树）。</summary>
    public IReadOnlyList<AgentArchiveMetadata> GetArchiveMetadatas()
    {
        return _archiveMetadata.Values.ToList().AsReadOnly();
    }

    /// <summary>移除归档元数据（句柄读档重建成功后清理；agent 销毁时清理）。不存在返回 false。</summary>
    public bool RemoveArchive(string handleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(handleId);
        return _archiveMetadata.TryRemove(handleId, out _);
    }

    /// <summary>空闲态预记录（发请求前调用，见 S4 的 RecordIdleSnapshot）——覆盖单槽快照。</summary>
    public void RecordIdleSnapshot(AgentArchiveMetadata idleSnapshot)
    {
        ArgumentNullException.ThrowIfNull(idleSnapshot);
        _lastIdleSnapshot = idleSnapshot;
    }

    /// <summary>取上次空闲态快照（可归档运行态归档回退用）。无快照返回 null。</summary>
    public AgentArchiveMetadata? TryGetLastIdleSnapshot() => _lastIdleSnapshot;

    /// <summary>清空上次空闲态快照（空闲态归档后不再需要回退）。</summary>
    public void ClearIdleSnapshot() => _lastIdleSnapshot = null;

    // ═══════════════════════════════════════════
    //  树快照（QB2-a / R4）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 获取句柄树快照——以本管理器为根的 DTO 递归树。
    /// agent 句柄（TargetAgentId 非空）指向的子 agent 管理器经 AgentRegistry 递归展开。
    /// 根 agent 的管理器为句柄树根节点（根 agent 句柄由宿主持有、不入任何管理器）。
    /// </summary>
    public HandleTreeSnapshot GetTreeSnapshot()
    {
        var handles = _handles.Values
            .Select(h => new HandleNodeSnapshot(h.HandleId, h.GetType().Name, h.State, h.TargetAgentId, h.CreatedAt))
            .ToList();

        // 子 agent 子树递归展开
        var children = new List<HandleTreeSnapshot>();
        foreach (var handle in _handles.Values)
        {
            if (handle.TargetAgentId is { } childAgentId)
            {
                var childAgent = Orange.Ams.AgentRegistry.Get(childAgentId);
                var childManager = childAgent?.HandleManager;
                if (childManager is not null)
                {
                    children.Add(childManager.GetTreeSnapshot());
                }
            }
        }

        return new HandleTreeSnapshot(AgentId, handles, children);
    }

    /// <summary>
    /// 多父检测（R3 验收：多父场景可被检测，静态分析异常）。
    /// 遍历本管理器句柄，若两个句柄指向同一 TargetAgentId 则抛异常（严格树单父语义破坏）。
    /// </summary>
    public void ValidateSingleParent()
    {
        var seen = new HashSet<Guid>();
        foreach (var handle in _handles.Values)
        {
            if (handle.TargetAgentId is { } childAgentId)
            {
                if (!seen.Add(childAgentId))
                    throw new InvalidOperationException(
                        $"句柄树多父异常：多个句柄指向子 Agent '{childAgentId}'（严格树单父语义被破坏）");
            }
        }
    }
}
#endif
