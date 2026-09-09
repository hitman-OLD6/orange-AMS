using Orange.Ams.Tools;

namespace Orange.Ams.Tests.TestHelpers;

/// <summary>
/// 模拟工具可见性贡献者--返回预设的白名单/黑名单工具名集合。
/// </summary>
public class MockToolVisibilityContributor : IToolVisibilityContributor
{
    private readonly HashSet<string> _visibleTools;
    private HashSet<string> _excludedTools = new();

    public MockToolVisibilityContributor(params string[] visibleTools)
    {
        _visibleTools = new HashSet<string>(visibleTools);
    }

    /// <summary>设置黑名单工具名集合，返回 this 支持链式调用。</summary>
    public MockToolVisibilityContributor WithExcluded(params string[] excluded)
    {
        _excludedTools = new HashSet<string>(excluded);
        return this;
    }

    public IReadOnlyCollection<string> GetVisibleTools() => _visibleTools;

    public IReadOnlyCollection<string> GetExcludedTools() => _excludedTools;
}
