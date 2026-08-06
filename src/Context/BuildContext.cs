namespace Orange.Ams;

/// <summary>
/// 构建上下文——构建方法执行时提供的共享环境。
/// </summary>
public sealed class BuildContext
{
    /// <summary>Section 遍历顺序（硬编码，参考旧项目 ContextPartition 枚举）。</summary>
    public static readonly IReadOnlyList<string> DefaultSectionOrder = new[]
    {
        "system", "phase", "instruction", "context-prompt", "goal",
        "tool", "document",
        "operation-log", "hard-info-table", "conversation", "review-input", "inquiry", "delegation",
        "doc-location",
        "plan"
    };

    /// <summary>Section 遍历顺序。</summary>
    public IReadOnlyList<string> SectionOrder { get; }

    public BuildContext()
    {
        SectionOrder = DefaultSectionOrder;
    }
}
