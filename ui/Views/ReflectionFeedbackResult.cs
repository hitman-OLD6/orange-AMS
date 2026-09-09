namespace Orange.Ams.UI.Views;

/// <summary>
/// 反思反馈结果——用户在弹出的反思反馈窗口中提供的信息（两字段均可空）。
/// Question：主要问题/反馈；SkillInstruction：skill 生成/优化指示。
/// </summary>
public sealed record ReflectionFeedbackResult(string Question, string SkillInstruction)
{
    /// <summary>两字段均空（仍可发起反思——仅注入基础文案）。</summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(Question) && string.IsNullOrWhiteSpace(SkillInstruction);

    /// <summary>
    /// 合成聚焦段文本（仅非空字段）：`## 本次反思的主要问题` / `## Skill 生成/优化指示`。
    /// 两字段均空时返回 null（调用方只注入基础文案）。
    /// </summary>
    public string? BuildQuestionPrompt()
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(Question))
            parts.Add($"## 本次反思的主要问题\n{Question.Trim()}");
        if (!string.IsNullOrWhiteSpace(SkillInstruction))
            parts.Add($"## Skill 生成/优化指示\n{SkillInstruction.Trim()}");
        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }
}
