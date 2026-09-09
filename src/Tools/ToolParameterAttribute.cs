namespace Orange.Ams.Tools;

/// <summary>标记参数为工具参数。</summary>
[AttributeUsage(AttributeTargets.Parameter, AllowMultiple = false)]
public sealed class ToolParameterAttribute : Attribute
{
    /// <summary>参数描述（必填）。</summary>
    public string Description { get; }

    public ToolParameterAttribute(string description)
    {
        Description = description ?? throw new ArgumentNullException(nameof(description));
    }
}
