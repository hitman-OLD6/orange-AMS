using Orange.Ams.Serialization;
using Orange.Ams.Systems;

namespace Orange.Ams;

/// <summary>
/// 归档模块——框架模块，归档/读档/唤醒机制的运行时宿主（ADR 0025）。
/// 持有 IArchiveStore 引用 + ArchiveSystem（存档/读档/唤醒机制）。
/// 作为必填框架模块加入 AgentOptions（第十个模块），供委托归档/唤醒使用。
/// 无可持久化状态，Serialize 返回空对象，Deserialize 空操作。
/// </summary>
public sealed class ArchiveModule : FrameworkModuleBase
{
    /// <summary>存档存储后端（归档/读档持久化）。</summary>
    public IArchiveStore Store { get; internal set; }

    /// <summary>归档机制（强类型属性）。</summary>
    public ArchiveSystem? ArchiveSystem { get; private set; }

    /// <summary>创建归档模块（注入共享存档存储）。</summary>
    public ArchiveModule(IArchiveStore store)
    {
        Store = store ?? throw new ArgumentNullException(nameof(store));
    }

    /// <summary>读档用无参构造（反射创建空壳，Store 由 ArchiveSystem 在组装时注入）。</summary>
    internal ArchiveModule()
    {
        Store = null!;
    }

    /// <summary>创建附着的 System：ArchiveSystem。</summary>
    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        ArchiveSystem = new ArchiveSystem(this, owner);
        yield return ArchiveSystem;
    }

    /// <inheritdoc />
}

