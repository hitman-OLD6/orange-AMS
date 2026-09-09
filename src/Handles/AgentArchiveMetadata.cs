namespace Orange.Ams.Handles;

/// <summary>
/// 汇报条目——句柄元数据汇报列表的单元（读档重审 2026-08-22）。
/// 子 agent 每次汇报（SubmitReport）追加一条，不覆盖，构成汇报历史链；全部注入父 agent 上下文。
/// </summary>
public sealed record ReportEntry
{
    /// <summary>汇报类型标识（对应 ReportDefinition.TypeId）。</summary>
    public required string ReportTypeId { get; init; }

    /// <summary>汇报 JSON 内容。</summary>
    public required string ReportJson { get; init; }

    /// <summary>汇报归属 RoleId（汇报时快照，供 Role 可见性过滤）。</summary>
    public string? OwnerRoleId { get; init; }

    /// <summary>汇报提交时间（UTC），汇报历史链顺序依据。</summary>
    public DateTime SubmittedAt { get; init; } = DateTime.UtcNow;
}

/// <summary>
/// agent 句柄归档元数据（Agent Archive Metadata）——持久化储存的句柄元数据，写入归档管理器（S2，IQ4）。
/// 含归档信息与恢复依据（步骤位置 StepId）；读档时从管理器获取所有子 agent 的参数，据此重建句柄树（R4）。
/// 与存活句柄解耦：句柄"完成即销毁"不影响已归档元数据。
/// </summary>
public sealed record AgentArchiveMetadata
{
    /// <summary>agent 句柄 = DelegationId（根句柄 = "root-agent"）。</summary>
    public required string HandleId { get; init; }

    /// <summary>父句柄 Id（句柄树重建依据；根句柄为 null——根键无父只出现在键位）。</summary>
    public string? ParentHandleId { get; init; }

    /// <summary>指向的子 Agent（句柄树展开依据；无子 agent 时为 null）。</summary>
    public Guid? TargetAgentId { get; init; }

    /// <summary>当前步骤位置（StepIds 常量值）——统一恢复模型的步骤位置承载（归档重构）。</summary>
    public string StepId { get; init; } = string.Empty;

    /// <summary>归档意图（IQ7 裁定入元数据，诊断/重建依据）。</summary>
    public ArchiveIntent Intent { get; init; } = ArchiveIntent.StopTerminate;

    /// <summary>可选用户输入（空闲态两变体：非空 = 有待发输入）。</summary>
    public string? PendingUserInput { get; init; }

    /// <summary>对话条目边界（可归档运行态回退用）。</summary>
    public int ConversationBoundary { get; init; }

    /// <summary>归档时间（UTC）。</summary>
    public DateTime ArchivedAt { get; init; } = DateTime.UtcNow;

    /// <summary>委托作用（Delegation Purpose，实例级用途描述，自由字符串，可空）——对子 agent 不可见，仅作句柄元数据。</summary>
    public string? Purpose { get; init; }

    /// <summary>委托类型 TypeId（句柄元数据快照用）。</summary>
    public string? DelegationTypeId { get; init; }

    /// <summary>子 agent 归档 ID（完整存档 ID，{agentId}#{version}）——委托完成后归档写入。</summary>
    public string? ChildArchiveId { get; init; }

    /// <summary>汇报列表（读档重审 2026-08-22）——一个元数据携带多个汇报，追加式不覆盖，全部注入。</summary>
    public List<ReportEntry> Reports { get; init; } = new();

    /// <summary>
    /// 是否为主 agent 间委托（主通道）受理句柄元数据——TargetAgentId 指向同级目标主 agent（非子 agent）。
    /// 归档系统（BuildMetaChildren/UpdateIndex）据此跳过，避免把同级主 agent 误登记为子 agent 污染 meta/index（S2 修复）。
    /// </summary>
    public bool IsMainChannel { get; init; }
}
