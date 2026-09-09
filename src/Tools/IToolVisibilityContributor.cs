namespace Orange.Ams.Tools;

/// <summary>
/// 工具可见性贡献者--白名单 + 黑名单模式。
/// 白名单（GetVisibleTools）返回当前可见的工具名称集合；黑名单（GetExcludedTools）返回要排除的工具名称集合。
/// 最终可见集 = 所有贡献者白名单的并集 - 所有贡献者黑名单的并集。
/// </summary>
public interface IToolVisibilityContributor
{
    /// <summary>获取当前可见的工具名称集合（白名单）。空集 = 不贡献（弃权）。</summary>
    IReadOnlyCollection<string> GetVisibleTools();

    /// <summary>
    /// 获取要排除的工具名称集合（黑名单）。默认返回空集 = 不排除任何工具（弃权）。
    /// 黑名单为全局跨贡献者排除--任一贡献者的黑名单可排除其他贡献者白名单贡献的工具。
    /// </summary>
    IReadOnlyCollection<string> GetExcludedTools() => Array.Empty<string>();
}
