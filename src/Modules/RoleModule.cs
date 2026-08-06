using System.Text.Json.Nodes;

using Orange.Ams.Assets;
using Orange.Ams.Context;
using Orange.Ams.Editing;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 角色模块--核心模块，管理 Agent 角色与行为。
/// 实现 IContextContributor，注入角色提示词到 system section。
/// 实现 IToolVisibilityContributor（白名单叠加模型），贡献 AllowedToolNames 作为基线可见白名单--
/// 该 Role 允许使用的工具对该 Agent 可见，其余默认不可见。其余贡献者（ConversationModule/FileWindowModule/ReportModule）
/// 在此基线上叠加贡献各自门控工具。字段与 RoleDefinition 一致，由 RoleModule.CreateFrom(RoleDefinition) 工厂方法生成。
/// Role 切换 = 更换内部数据（role 管理器模式），实例稳定（区别于其他核心模块的构造时绑定）。
/// </summary>
[ContextContributor(100)]
public sealed class RoleModule : CoreModuleBase, IContextContributor, IToolVisibilityContributor, IExternallyEditable
{
    /// <summary>角色唯一标识。</summary>
    public string RoleId { get; private set; }

    /// <summary>角色名称。</summary>
    public string Name { get; private set; }

    /// <summary>角色提示词文本。</summary>
    public string PromptText { get; private set; }

    /// <summary>委托白名单--该 Role 允许发起的委托类型 TypeId 集合。</summary>
    public IReadOnlySet<string> AllowedDelegationTypes { get; private set; }

    /// <summary>工具白名单--该 Role 允许使用的工具名集合。</summary>
    public IReadOnlySet<string> AllowedToolNames { get; private set; }

    /// <summary>标签声明（I5）--Role 声明的标签；标签匹配包标签（交集非空）→ 自动获得该包全部工具可见性。</summary>
    public IReadOnlySet<string> AllowedTags { get; private set; }

    /// <summary>
    /// 运行时扩展工具白名单（运行时按需注入的额外工具）。
    /// 不在 RoleDefinition 中定义，由外部运行时设置。GetVisibleTools 返回并集。
    /// ApplyRole 不清空此集合（Role 切换后扩展仍生效）。
    /// </summary>
    public HashSet<string> ExtraAllowedToolNames { get; } = new();

    /// <summary>所需模态接口集合--该 Role 声明需要的模态接口类型。</summary>
    public IReadOnlySet<Type> RequiredModalities { get; private set; }

    /// <summary>
    /// 角色定义引用（框架级静态数据，ADR 0029）。
    /// 由 CreateFrom() 设置，ConfigSystem 从中取 Role 级配置覆盖（RoleConfigs）。
    /// 读档时从 RoleDefinitionRegistry 按 RoleId 恢复。
    /// </summary>
    public RoleDefinition? RoleDefinition { get; private set; }

    /// <summary>Role 切换机制（附着本模块，编排 Role 切换 + Config re-merge）。CreateSystems 时创建。</summary>
    public RoleSwitchSystem? RoleSwitchSystem { get; private set; }

    // N-3：片段元数据快照（ApplyRole 加载时捕获）——Build 用快照而非实时查管理器，
    // 保证与加载时 PromptText 快照语义一致（管理器内容在 agent 存活期可能被外部修改）
    private PromptFragmentInfo? _fragmentInfoSnapshot;

    /// <summary>框架注入：设置 RoleDefinition 引用（由 RoleModule.CreateFrom/ApplyRole 调用）。</summary>
    internal void SetRoleDefinition(RoleDefinition definition)
    {
        RoleDefinition = definition ?? throw new ArgumentNullException(nameof(definition));
    }

    /// <summary>
    /// 从 RoleDefinition 创建 RoleModule（POCO 定义 → 运行时模块 工厂）。
    /// 复用 ApplyRole 作为单一数据入口。
    /// </summary>
    public static RoleModule CreateFrom(RoleDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var module = new RoleModule();
        module.ApplyRole(definition);
        return module;
    }

    /// <summary>
    /// 创建附着的 System：RoleSwitchSystem（编排 Role 切换 + Config re-merge）。
    /// </summary>
    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        var system = new RoleSwitchSystem(this, owner);
        this.RoleSwitchSystem = system;
        yield return system;
    }

    /// <summary>
    /// 公开 Role 切换入口（grill Q2 决策A）。
    /// 转发到内部 RoleSwitchSystem.SwitchRole，保持 System internal 封装。
    /// </summary>
    public void SwitchRole(string targetRoleId)
    {
        if (RoleSwitchSystem is null)
            throw new InvalidOperationException("RoleSwitchSystem 未初始化--RoleModule 未注册到 Agent");
        RoleSwitchSystem.SwitchRole(targetRoleId);
    }

    /// <summary>
    /// 切换 Role 数据（role 管理器模式）：更新全部字段 + RoleDefinition 引用。
    /// 仅换数据，不触发 ConfigSystem.Remerge（re-merge 归 RoleSwitchSystem 编排）。
    /// 清空 ExtraAllowedToolNames（运行时扩展不跨 Role 切换保持）。
    /// </summary>
    internal void ApplyRole(RoleDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ExtraAllowedToolNames.Clear();
        RoleId = definition.RoleId;
        Name = definition.Name;
        PromptText = definition.PromptText;
        // POCO 集合（List<string>）→ 运行时不可变集合（IReadOnlySet）
        AllowedDelegationTypes = new HashSet<string>(definition.AllowedDelegationTypes);
        AllowedToolNames = new HashSet<string>(definition.AllowedToolNames);
        AllowedTags = new HashSet<string>(definition.AllowedTags);
        RequiredModalities = definition.ResolveRequiredModalities();
        SetRoleDefinition(definition);
        // N-3：加载/切换时捕获片段元数据快照（与 PromptText 快照同一时刻）
        _fragmentInfoSnapshot = definition.PromptFragmentId is { } fid
            ? PromptFragmentManager.Instance.GetInfo(fid)
            : null;
    }

    /// <summary>
    /// 构造角色模块。由 RoleModule.CreateFrom(RoleDefinition) 工厂方法调用。
    /// </summary>
    public RoleModule(
        string roleId,
        string name,
        string promptText,
        IReadOnlySet<string> allowedDelegationTypes,
        IReadOnlySet<string> allowedToolNames,
        IReadOnlySet<Type>? requiredModalities = null,
        IReadOnlySet<string>? allowedTags = null)
    {
        RoleId = roleId ?? throw new ArgumentNullException(nameof(roleId));
        Name = name ?? throw new ArgumentNullException(nameof(name));
        PromptText = promptText ?? throw new ArgumentNullException(nameof(promptText));
        AllowedDelegationTypes = allowedDelegationTypes ?? throw new ArgumentNullException(nameof(allowedDelegationTypes));
        AllowedToolNames = allowedToolNames ?? throw new ArgumentNullException(nameof(allowedToolNames));
        RequiredModalities = requiredModalities ?? new HashSet<Type>();
        AllowedTags = allowedTags ?? new HashSet<string>();
    }

    /// <summary>读档用无参构造（反射创建空壳）。</summary>
    internal RoleModule()
    {
        RoleId = "";
        Name = "";
        PromptText = "";
        AllowedDelegationTypes = new HashSet<string>();
        AllowedToolNames = new HashSet<string>();
        RequiredModalities = new HashSet<Type>();
        AllowedTags = new HashSet<string>();
    }

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        writer.Write("roleId", RoleId);
        writer.Write("name", Name);
        writer.Write("promptText", PromptText);
        var delegationTypes = new JsonArray();
        foreach (var t in AllowedDelegationTypes)
            delegationTypes.Add(t);
        writer.Write("allowedDelegationTypes", delegationTypes);
        var toolNames = new JsonArray();
        foreach (var t in AllowedToolNames)
            toolNames.Add(t);
        writer.Write("allowedToolNames", toolNames);
        var allowedTags = new JsonArray();
        foreach (var t in AllowedTags)
            allowedTags.Add(t);
        writer.Write("allowedTags", allowedTags);
        // ExtraAllowedToolNames 归档（grill 模式运行时注入，读档后恢复）
        var extraToolNames = new JsonArray();
        foreach (var t in ExtraAllowedToolNames)
            extraToolNames.Add(t);
        writer.Write("extraAllowedToolNames", extraToolNames);
        var modalityTypes = new JsonArray();
        foreach (var t in RequiredModalities)
            modalityTypes.Add(t.FullName);
        writer.Write("requiredModalities", modalityTypes);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        RoleId = reader.ReadString("roleId");
        Name = reader.ReadString("name");
        PromptText = reader.ReadString("promptText");
        AllowedDelegationTypes = ReadStringSet(reader, "allowedDelegationTypes");
        AllowedToolNames = ReadStringSet(reader, "allowedToolNames");
        AllowedTags = ReadStringSet(reader, "allowedTags");
        RequiredModalities = ReadTypeSet(reader, "requiredModalities");

        // 恢复 ExtraAllowedToolNames
        ExtraAllowedToolNames.Clear();
        if (reader.ReadArray("extraAllowedToolNames") is { } extraArr)
        {
            foreach (var item in extraArr)
            {
                if (item?.GetValue<string>() is { } s)
                    ExtraAllowedToolNames.Add(s);
            }
        }

        // 从全局注册表恢复 RoleDefinition 引用（按 RoleId 查找）
        RoleDefinition = RoleDefinitionRegistry.Get(RoleId);
    }

    private static IReadOnlySet<string> ReadStringSet(ArchiveReader reader, string key)
    {
        var set = new HashSet<string>();
        if (reader.ReadArray(key) is { } arr)
        {
            foreach (var item in arr)
            {
                if (item?.GetValue<string>() is { } s)
                    set.Add(s);
            }
        }
        return set;
    }

    /// <summary>从归档读取模态接口类型集合（经 ModalityTypeResolver：注册表 → Type.GetType → 全程序集回退）。</summary>
    private static IReadOnlySet<Type> ReadTypeSet(ArchiveReader reader, string key)
    {
        var set = new HashSet<Type>();
        if (reader.ReadArray(key) is { } arr)
        {
            foreach (var item in arr)
            {
                if (item?.GetValue<string>() is not { } typeName)
                    continue;

                var type = ModalityTypeResolver.Resolve(typeName);
                if (type is not null)
                    set.Add(type);
            }
        }
        return set;
    }

    /// <summary>
    /// 构建上下文：注入角色提示词到 system section。
    /// 反思状态（R9）开启且 Role 有片段引用时，注入附带元数据包装
    /// （&lt;prompt-fragment id/version/path/editable&gt;...&lt;/prompt-fragment&gt;），
    /// 使 agent 感知可访问/修改的片段范围；非反思状态与现有一致。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        var text = PromptText;
        if (Owner?.Config?.ReflectionMode == true && RoleDefinition?.PromptFragmentId is not null)
        {
            // N-3：使用 ApplyRole 时的快照（与 PromptText 同一加载时刻），避免实时查管理器的不一致
            var info = _fragmentInfoSnapshot;
            if (info is not null)
            {
                // R3：反思模式包装统一 ====== 隔断 + XML 风格（ReflectionWrapping）
                text = ReflectionWrapping.Wrap("prompt-fragment", new Dictionary<string, string>
                {
                    ["id"] = info.Id,
                    ["version"] = info.Version,
                    ["path"] = info.FilePath ?? "",
                    ["editable"] = info.Editable.ToString().ToLowerInvariant(),
                }, text);
            }
        }
        var fragment = new Fragment(Guid.NewGuid().ToString(), text);
        var message = new Message(Guid.NewGuid().ToString(), AuthorRole.System, new[] { fragment });
        var entry = new SingleMessageEntry(Guid.NewGuid().ToString(), message);
        operations.Add(new InjectOperation("system", entry));
        return operations;
    }

    /// <summary>
    /// 贡献工具可见性（白名单叠加模型）：返回 AllowedToolNames ∪ ExtraAllowedToolNames ∪ 标签匹配包展开工具名 作为基线可见白名单。
    /// 该 Role 允许的工具对该 Agent 可见，其余默认不可见。其余贡献者（ConversationModule/FileWindowModule/ReportModule）
    /// 在此基线上叠加贡献各自门控工具。Agent 构造时注册为可见性贡献者。
    /// ExtraAllowedToolNames 为运行时扩展（按需注入的额外工具）。
    /// 标签展开（I5）：Role 标签 ∩ 包标签（交集非空）→ 该包全部工具全名加入可见集（白名单并集 - 黑名单并集模式不变）。
    /// </summary>
    public IReadOnlyCollection<string> GetVisibleTools()
    {
        var combined = new HashSet<string>(AllowedToolNames);
        combined.UnionWith(ExtraAllowedToolNames);

        // 标签 → 包 → 工具全名 实时展开（包数量少，无缓存需求）
        foreach (var tag in AllowedTags)
        {
            foreach (var packageId in ToolPackageRegistry.GetPackagesByTag(tag))
                combined.UnionWith(ToolPackageRegistry.GetPackageToolNames(packageId));
        }

        return combined;
    }

    // ===== IExternallyEditable（外部编辑，ADR 0033）=====

    /// <inheritdoc />
    /// <remarks>仅暴露 PromptText（IQ8）。RoleId/Name/白名单/RoleDefinition 不写入快照（不暴露）。</remarks>
    public EditSnapshotWriter WriteSnapshot()
    {
        var w = new EditSnapshotWriter();
        w.WriteType("RoleModule");
        w.Write("promptText", PromptText);
        return w;
    }

    /// <inheritdoc />
    /// <remarks>仅修改 PromptText（IQ8）。不修改 RoleId/白名单/RoleDefinition（避免一致性分裂）。</remarks>
    public void ApplySnapshot(EditSnapshotReader reader)
    {
        PromptText = reader.Read<string>("promptText");
    }
}
