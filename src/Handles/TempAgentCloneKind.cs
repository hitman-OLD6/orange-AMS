namespace Orange.Ams.Handles;

/// <summary>
/// 临时 agent 克隆类型（临时 agent 句柄）——grill 流程两个克隆 agent 的区分。
/// 决定句柄归档行为与读档续跑策略（R5/IQ-R5-6）：
/// - TempParent：临时父（GrillAnswererRole），单实例跨多轮复用 → 归档写元数据，读档主动重建 + 惰性兜底。
/// - Reviewer：验收者（GrillReviewerRole），每轮独立克隆 → 归档 no-op，读档仅惰性兜底。
/// </summary>
public enum TempAgentCloneKind
{
    /// <summary>临时父（GrillAnswererRole）——单实例跨多轮复用。</summary>
    TempParent,

    /// <summary>验收者（GrillReviewerRole）——每轮独立克隆，不持久化。</summary>
    Reviewer,

    /// <summary>临时对齐者（GrillAlignerRole，管理者 grill）——单实例跨对齐阶段，对齐完成即销毁，不持久化。</summary>
    TempAligner,
}
