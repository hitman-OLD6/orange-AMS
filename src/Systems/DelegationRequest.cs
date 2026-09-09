namespace Orange.Ams.Systems;

/// <summary>
/// 委托请求 DTO——承载委托创建期字段（I9b 裁定 a）。
/// 由 SubmitDelegation 协调入口构造，传入服务构造函数。
/// <see cref="Purpose"/>（委托作用）不进 request、只进句柄元数据（对子 agent 不可见，R4）。
/// </summary>
public sealed record DelegationRequest
{
    /// <summary>原始委托 JSON 内容（供服务格式化委托）。</summary>
    public required string DelegationJson { get; init; }

    /// <summary>委托所属 layer 标识（ADR 0027，可选）。</summary>
    public string? LayerId { get; init; }

    /// <summary>是否启用 grill 对齐流程（默认 false）。</summary>
    public bool UseGrill { get; init; }

    /// <summary>发起委托的工具调用 ID（SubmitDelegation/LoadAgentArchive），用于汇报定位注入。可选。</summary>
    public string? ToolCallId { get; init; }

    /// <summary>要预装到子 Agent 的 Skill ID 列表（可选，仅 SubAgent 类服务生效）。</summary>
    public string[]? SkillIds { get; init; }
}
