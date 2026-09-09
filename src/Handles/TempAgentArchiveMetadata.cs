namespace Orange.Ams.Handles;

/// <summary>
/// 临时 agent 句柄归档元数据（R5/IQ-R5-7 裁定 a：最小化，仅克隆类型）。
/// 存放于创建者 agent 的 <c>GrillBackendModule</c>（IQ-R5-2 裁定 a："对应 grill 模块"重解释为创建者侧模块），
/// 随创建者存档持久化。重建参数从创建者侧反查（DelegationModule.ParentAgentId 定位父 agent），
/// 不冗余存储父/子 agent 引用（避免易失引用）。
/// </summary>
public sealed record TempAgentArchiveMetadata
{
    /// <summary>克隆类型（TempParent=可主动重建；Reviewer=归档 no-op，不写入）。</summary>
    public required TempAgentCloneKind CloneKind { get; init; }

    /// <summary>归档时间（UTC）。</summary>
    public DateTime ArchivedAt { get; init; } = DateTime.UtcNow;
}
