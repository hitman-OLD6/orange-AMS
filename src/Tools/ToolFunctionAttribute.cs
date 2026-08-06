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
    /// 历史参数截断长度（可选，默认 0=不截断）。
    /// 大于 0 时，上下文构建中该工具的 ToolCallRecord 参数被递归截断--
    /// 每个 string 值长度 > 2L 时保留首尾各 L 字符、中间以省略量标注替代，重组为合法 JSON。
    /// 原始参数保留在记录中供读档恢复。
    /// </summary>
    public int TruncateArgumentsInHistory { get; set; }

    public ToolFunctionAttribute(string description)
    {
        Description = description ?? throw new ArgumentNullException(nameof(description));
    }
}
