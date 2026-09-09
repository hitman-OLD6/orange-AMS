using System.Text.Json.Nodes;

using Orange.Ams.Bridges;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 普通模块抽象基类——实现 IModule + IArchiveSerializable，提供模块基础能力 + 归档读写基础。
/// 归档读写采用 writer/reader 模式：模块覆写 WriteArchive/ReadArchive 写入/读取自身可持久化状态，
/// 无状态模块无需覆写（基类默认空操作，Serialize 返回空 JsonObject）。
/// 基类统一实现 IArchiveSerializable.Serialize/Deserialize，确保所有模块（含无状态）均参与归档，
/// 读档前后模块数量一致。
/// </summary>
public abstract class ModuleBase : IModule, IArchiveSerializable
{
    private readonly List<ISystem> _attachedSystems = new();

    private string? _instanceId;

    /// <summary>模块类型标识，返回运行时类型名称。</summary>
    public string ModuleTypeId => GetType().Name;

    /// <summary>
    /// 模块实例标识——全局唯一，格式 {agentId:N}/{ModuleTypeId}/{guid前8位}。
    /// 由所属 Agent.Id + 模块类型标识 + 随机 GUID 前 8 位组成，区分同 Agent 内同类型多实例。
    /// 注册到 Agent 后方可访问（需 Owner.Id），首次访问惰性生成。
    /// 存档/读档时由基类 Serialize/Deserialize 自动保留（归档键 __instanceId），读档恢复而非重生成。
    /// </summary>
    public string InstanceId
    {
        get
        {
            if (_instanceId is not null)
                return _instanceId;

            if (Owner is null)
                throw new InvalidOperationException("模块未注册到 Agent，无法生成实例标识 InstanceId");

            _instanceId = $"{Owner.Id:N}/{ModuleTypeId}/{Guid.NewGuid().ToString("N")[..8]}";
            return _instanceId;
        }
    }

    /// <summary>所属 Agent 容器引用。子类可写，外部只读。</summary>
    public Agent? Owner
    {
        get => field;
        protected set => field = value;
    }

    /// <summary>已附加到本模块的机制列表。</summary>
    public IReadOnlyList<ISystem> AttachedSystems => _attachedSystems;

    /// <summary>
    /// 创建本模块拥有的机制实例。默认返回空集合，子类按需覆写。
    /// </summary>
    public virtual IEnumerable<ISystem> CreateSystems(Agent owner) => [];

    /// <summary>按类型查询附着的 System（备用方法，优先使用强类型属性）。</summary>
    public T? GetSystem<T>() where T : class, ISystem
    {
        return _attachedSystems.OfType<T>().FirstOrDefault();
    }

    /// <summary>
    /// 将本模块注册到指定 Agent 容器。
    /// </summary>
    protected void RegisterTo(Agent agent)
    {
        Owner = agent;
        agent.RegisterModule(this);
    }

    /// <summary>
    /// 普通模块公开注册路径（ADR 0021）。三道合法性校验后调用 RegisterTo。
    /// 核心/框架/桥接模块须走各自专属路径（会调 CreateSystems），走此路径会静默丢失 System。
    /// </summary>
    public void Register(Agent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        if (Owner is not null)
            throw new InvalidOperationException("模块已注册到 Agent，不可重复注册或跨 Agent 重注册");

        if (this is CoreModuleBase or FrameworkModuleBase or BridgeModuleBase or BackendModuleBase)
            throw new InvalidOperationException(
                "核心/框架/桥接/后端模块须走各自专属注册路径（RegisterCoreFrameworkModule / RegisterBridgeModule / RegisterBackendModule），不可走普通模块 Register");

        RegisterTo(agent);
    }

    /// <summary>框架注入：附加机制到本模块。</summary>
    internal void AttachSystem(ISystem system)
    {
        _attachedSystems.Add(system);
    }

    /// <summary>框架注入：直接设置 Owner（用于 Agent 构造函数内的批量注册）。</summary>
    internal void SetOwner(Agent agent) => Owner = agent;

    /// <summary>
    /// 销毁回调——Agent.Destroy 时遍历所有模块调用。默认空实现，子类按需覆写释放自有资源。
    /// </summary>
    protected internal virtual void OnDestroy() { }

    /// <summary>
    /// 从所属 agent 删除自身（外部删除接口 <see cref="Orange.Ams.Editing.IExternallyDeletable"/> 的默认注销实现）。
    /// 默认执行完整注销：上下文贡献者 + 工具可见性贡献者 + 从 Agent 容器移除。
    /// 实现类 override 时先处理自身特有资源（如委托后端递归销毁子 agent），最后调用 <c>base.DeleteSelf()</c>。
    /// </summary>
    public virtual void DeleteSelf()
    {
        if (Owner is null)
            return;

        if (this is IContextContributor contextContributor)
            Owner.ContextManager?.UnregisterContributor(contextContributor);
        if (this is IToolVisibilityContributor visibilityContributor)
            Owner.ToolRegistry?.UnregisterVisibilityContributor(visibilityContributor);
        Owner.RemoveModule(this);
    }

    // ═══════════════════════════════════════════
    //  归档读写（writer/reader 模式）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 写入模块可持久化状态。有状态的模块覆写此方法通过 writer 写入字段。
    /// 无状态模块无需覆写——基类默认空操作，Serialize 返回空 JsonObject，确保模块仍被计入存档。
    /// </summary>
    protected virtual void WriteArchive(ArchiveWriter writer) { }

    /// <summary>
    /// 读取模块可持久化状态。有状态的模块覆写此方法通过 reader 读取字段。
    /// 无状态模块无需覆写——基类默认空操作。
    /// </summary>
    protected virtual void ReadArchive(ArchiveReader reader) { }

    /// <inheritdoc />
    /// <remarks>基类统一实现：创建 writer → 写入实例标识 → 调 WriteArchive → 返回 JsonObject。子类不应覆写此方法，覆写 WriteArchive。</remarks>
    public JsonObject Serialize()
    {
        var writer = new ArchiveWriter();
        writer.Write("__instanceId", InstanceId); // 框架管理：实例标识，读档时保留
        WriteArchive(writer);
        return writer.ToJsonObject();
    }

    /// <inheritdoc />
    /// <remarks>基类统一实现：创建 reader → 恢复实例标识 → 调 ReadArchive。子类不应覆写此方法，覆写 ReadArchive。</remarks>
    public void Deserialize(JsonObject data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var reader = new ArchiveReader(data);
        _instanceId = reader.ReadNullableString("__instanceId"); // 读档恢复实例标识（旧档无此键→null→惰性重生成）
        ReadArchive(reader);
    }
}
