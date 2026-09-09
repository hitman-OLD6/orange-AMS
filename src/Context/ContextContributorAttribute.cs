namespace Orange.Ams;

/// <summary>
/// 上下文贡献者特性——标记实现 IContextContributor 的类，指定构建优先级。
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ContextContributorAttribute : Attribute
{
    /// <summary>构建优先级，数值越小越先执行。</summary>
    public int Priority { get; }

    /// <summary>标记上下文贡献者并指定优先级。</summary>
    public ContextContributorAttribute(int priority)
    {
        Priority = priority;
    }
}
