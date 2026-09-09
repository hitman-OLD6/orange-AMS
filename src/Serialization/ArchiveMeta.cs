using Orange.Ams.Handles;
using Orange.Ams.Tools;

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

    /// <summary>
    /// AT 归档快照（旧承载）——句柄树快照（含每个句柄的步骤位置/委托作用/委托类型/子归档 ID/激活列表）。
    /// [职责说明]（阶段 4 G4 裁定，2026-08-18）快照已迁出 meta.json：主 agent 归档时经
    /// <c>IArchiveStore.SaveSnapshot</c> 独立落盘 at-snapshot.json（覆盖式单文件 = 最新版快照，裁定 3-a）。
    /// 本字段保留为可空兼容（不写入新数据），供旧存档（仍含 HandleTree）读档回退读取。
    /// </summary>
    public List<HandleSnapshotEntry> HandleTree { get; set; } = new();
}

/// <summary>
/// AT 归档快照中的单个句柄节点（句柄树快照节点，归档持久化）。
/// 每句柄节点记 HandleId/父HandleId/TargetAgentId/Purpose/DelegationTypeId/ChildArchiveId。
/// 与运行时诊断用的句柄树快照（HandleTreeSnapshot）区分——本类型是归档持久化的快照。
/// </summary>
public sealed class HandleSnapshotEntry
{
    /// <summary>句柄 Id（agent 句柄 = DelegationId；根句柄 = "root-agent"）。</summary>
    public string HandleId { get; set; } = string.Empty;

    /// <summary>父句柄 Id（根句柄为 null）。</summary>
    public string? ParentHandleId { get; set; }

    /// <summary>指向的子 Agent Id（无子 agent 为 null）。</summary>
    public Guid? TargetAgentId { get; set; }

    /// <summary>委托作用（Purpose，实例级用途描述，可空）。</summary>
    public string? Purpose { get; set; }

    /// <summary>委托类型 TypeId。</summary>
    public string? DelegationTypeId { get; set; }

    /// <summary>子 agent 归档 ID（完整存档 ID）。</summary>
    public string? ChildArchiveId { get; set; }

    /// <summary>是否为主 agent 间委托（主通道）受理句柄节点——TargetAgentId 指向同级主 agent（非子 agent），归档/读档恢复据此跳过。</summary>
    public bool IsMainChannel { get; set; }

    /// <summary>当前步骤位置（StepIds 常量值）。</summary>
    public string StepId { get; set; } = string.Empty;

    /// <summary>被暂停原步骤 Id（PausedStep 快照记录，其余 null）——还原挂起区用。</summary>
    public string? SuspendedStepId { get; set; }

    /// <summary>未完成 tool 句柄元数据列表（自动激活列表 tool 侧）。</summary>
    public List<ToolArchiveMetadata> PendingToolMetas { get; set; } = new();

    /// <summary>未完成 agent 句柄元数据列表（自动激活列表 agent 侧）。</summary>
    public List<AgentArchiveMetadata> PendingAgentMetas { get; set; } = new();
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
