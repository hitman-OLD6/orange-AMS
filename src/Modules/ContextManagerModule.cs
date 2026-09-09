using Orange.Ams.Systems;

namespace Orange.Ams;

/// <summary>
/// 上下文管理模块——核心模块，作为上下文贡献者注册表，编排上下文构建管线。
/// 贡献者为运行时注册对象（归档/读档时由 ArchiveSystem 重建），Serialize 返回空对象，Deserialize 空操作。
/// </summary>
public sealed class ContextManagerModule : CoreModuleBase
{
    private readonly List<IContextContributor> _contributors = new();
    private readonly List<IExtendedModalityContributor> _extendedContributors = new();
    private readonly Lock _lock = new();

    /// <summary>上下文构建机制（强类型属性）。</summary>
    public ContextBuildSystem? BuildSystem { get; private set; }

    /// <summary>注册上下文贡献者。</summary>
    public void RegisterContributor(IContextContributor contributor)
    {
        ArgumentNullException.ThrowIfNull(contributor);
        lock (_lock) _contributors.Add(contributor);
    }

    /// <summary>注销上下文贡献者。</summary>
    public void UnregisterContributor(IContextContributor contributor)
    {
        ArgumentNullException.ThrowIfNull(contributor);
        lock (_lock) _contributors.Remove(contributor);
    }

    /// <summary>获取所有已注册的上下文贡献者。</summary>
    public IReadOnlyList<IContextContributor> GetContributors()
    {
        lock (_lock) return _contributors.AsReadOnly();
    }

    /// <summary>注册拓展模态贡献者。</summary>
    public void RegisterExtendedModalityContributor(IExtendedModalityContributor contributor)
    {
        ArgumentNullException.ThrowIfNull(contributor);
        lock (_lock) _extendedContributors.Add(contributor);
    }

    /// <summary>注销拓展模态贡献者。</summary>
    public void UnregisterExtendedModalityContributor(IExtendedModalityContributor contributor)
    {
        ArgumentNullException.ThrowIfNull(contributor);
        lock (_lock) _extendedContributors.Remove(contributor);
    }

    /// <summary>获取所有已注册的拓展模态贡献者。</summary>
    public IReadOnlyList<IExtendedModalityContributor> GetExtendedModalityContributors()
    {
        lock (_lock) return _extendedContributors.AsReadOnly();
    }

    /// <summary>创建附着的 System：ContextBuildSystem。</summary>
    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        BuildSystem = new ContextBuildSystem(this, owner);
        yield return BuildSystem;
    }

    /// <inheritdoc />
}

