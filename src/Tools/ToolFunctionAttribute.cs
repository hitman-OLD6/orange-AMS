namespace Orange.Ams.Tools;

/// <summary>标记方法为工具函数。</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class ToolFunctionAttribute : Attribute
{
    /// <summary>函数描述（必填）。</summary>
    public string Description { get; }

    /// <summary>函数名覆盖（可选，null 时用方法名去掉 Async 后缀）。</summary>
    public string? Name { get; set; }

    /// <summary>工具超时秒数（可选，0 时使用全局默认，ADR 0024）。</summary>
    public int TimeoutSeconds { get; set; }

    /// <summary>是否使用委托默认超时（可选，默认 false）。true 时超时读 ConfigModule.DefaultDelegationTimeout 而非 DefaultToolTimeout。</summary>
    public bool UseDelegationTimeout { get; set; }

    /// <summary>读档恢复策略（可选，默认 Normal，ADR 0027）。委托工具标记 Delegation。</summary>
    public RestoreStrategy RestoreStrategy { get; set; } = RestoreStrategy.Normal;

    /// <summary>
    /// 历史调用记录保留个数（可选，默认 0=不限制）。
    /// 大于 0 时，上下文构建中该工具在对话历史里的调用记录按滚动窗口保留最近 N 次，
    /// 超出部分的最旧调用（call + result 成对）在上下文视图中被屏蔽，不注入给 agent。
    /// 原始记录保留在 ConversationModule 中供读档恢复与 UI 显示。
    /// </summary>
    public int HistoryRetentionCount { get; set; }

    public ToolFunctionAttribute(string description)
    {
        Description = description ?? throw new ArgumentNullException(nameof(description));
    }
}
