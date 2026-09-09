namespace Orange.Ams.Modules;

/// <summary>压缩投影动作。</summary>
public enum CompressionProjectionAction
{
    /// <summary>替换为摘要。</summary>
    ReplaceWithSummary,
    /// <summary>替换为原文关键信息摘录。</summary>
    ReplaceWithVerbatimCriticalInfo,
    /// <summary>替换为空（删除）。</summary>
    ReplaceWithEmpty,
    /// <summary>被锚点覆盖（引用 ReplaceWithSummary 锚点）。</summary>
    CoveredByAnchor
}

/// <summary>压缩投影记录--以 ConversationRecord.Id 为目标键。</summary>
public sealed record CompressionProjectionRecord(
    string ProjectionId,
    string TargetRecordId,
    CompressionProjectionAction Action,
    string? Content,
    string? AnchorProjectionId,
    IReadOnlyList<string>? SemanticLog,
    string CreatedByRoleId,
    DateTime CreatedAt,
    DateTime UpdatedAt);
