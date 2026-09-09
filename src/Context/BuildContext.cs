namespace Orange.Ams;

/// <summary>
/// 构建上下文——构建方法执行时提供的共享环境。
/// </summary>
public sealed class BuildContext
{
    /// <summary>Section 遍历顺序（硬编码，参考旧项目 ContextPartition 枚举）。</summary>
    /// <remarks>
    /// 三区设计（grill/context-section-ordering/）：
    /// 前缀区（会话内稳定 + 追加式）→ 中间区（可变化，不参与前缀缓存）→ 末尾区（注意力最强）。
    /// conversation = 最新对话（末尾区）；conversation-long = 长期对话历史（前缀区）。
    /// reference = 稳定缓存参考内容（skill/记忆/提示词片段，变化罕见）；document = 失效文件窗口（变化罕见），均在前缀区末尾。
    /// doc-location / plan 自末尾区下移到中间区最后（低频文档不占用末尾强注意力区，末尾区只留最新对话）。
    /// </remarks>
    public static readonly IReadOnlyList<string> DefaultSectionOrder = new[]
    {
        // 前缀区：会话内稳定（永久稳定 + 变化罕见的 reference/document）+ 追加式长期对话历史
        "system", "instruction", "delegation-workflow", "context-prompt", "goal", "reference", "document", "conversation-long",
        // 中间区：可变化内容（不参与前缀缓存）；末尾为低频文档 doc-location / plan
        // pending-delegations = 主 agent 委托槽（委托下行），delegation = 汇报（上行），两方向分离（2026-08-24 主 agent 间委托）
        "hard-info-table", "phase", "role-prompt", "workspace", "pending-delegations", "delegation", "inquiry", "review-input", "doc-location", "plan",
        // 末尾区：最新对话（注意力最强）
        "conversation"
    };

    /// <summary>Section 遍历顺序。</summary>
    public IReadOnlyList<string> SectionOrder { get; }

    public BuildContext()
    {
        SectionOrder = DefaultSectionOrder;
    }
}
