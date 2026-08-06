using System.Text.Json.Nodes;

using Orange.Ams.Serialization;

namespace Orange.Ams;

/// <summary>
/// SubAgent 后端模块——DelegationBackendModule 子类，子 Agent 委托后端。
/// 特有字段：ChildAgentId（子 Agent 标识）+ LinkedCts（子 Agent 终止开关）。
/// 执行状态归模块，System 不持状态。
/// OnChildAgentCreated 代码回调已移除（改由 DelegationDefinition.Hooks 承载，后续部分实现）。
/// </summary>
public class SubAgentBackendModule : GrillCapableBackendModule
{
    /// <summary>子 Agent 的 Id。</summary>
    public Guid ChildAgentId { get; internal set; }

    /// <summary>子 Agent Id（供基类汇报事件识别）。</summary>
    public override Guid ResolveChildAgentId() => ChildAgentId;

    /// <summary>子 Agent 终止开关（linked to parent ct）。运行时对象，存档记录取消状态。</summary>
    public CancellationTokenSource LinkedCts { get; internal set; } = new();

    /// <summary>绑定的 RoleId（从 SubAgentBackendConfig 提取）。</summary>
    internal string BoundRoleId { get; private set; }

    /// <summary>委托定义级配置覆盖（黑板 JSON，从 SubAgentBackendConfig 提取，可选）。</summary>
    internal IReadOnlyDictionary<string, JsonObject>? DelegationConfigs { get; }

    /// <summary>
    /// 要预装到子 Agent 的 Skill ID 列表（SubmitDelegation.skills_to_use 透传）。
    /// 持久化，唤醒时重新注入。可空 = 不预装。
    /// </summary>
    public string[]? SkillIds { get; internal set; }

    /// <summary>
    /// 构造 SubAgent 后端模块。
    /// </summary>
    public SubAgentBackendModule(
        string delegationId,
        string delegationTypeId,
        string boundRoleId,
        IReadOnlyDictionary<string, JsonObject>? delegationConfigs = null,
        string? layerId = null)
        : base(delegationId, delegationTypeId, layerId)
    {
        BoundRoleId = boundRoleId ?? throw new ArgumentNullException(nameof(boundRoleId));
        DelegationConfigs = delegationConfigs;
    }

    /// <summary>读档用无参构造（反射创建空壳）。</summary>
    internal SubAgentBackendModule() : base()
    {
        BoundRoleId = "";
    }

    /// <summary>创建附着的 System：SubAgentBackendSystem。</summary>
    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        var system = new SubAgentBackendSystem(this, owner);
        yield return system;
    }

    // ═══════════════════════════════════════════
    //  存档/读档——追加执行状态
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        base.WriteArchive(writer);
        writer.Write("childAgentId", ChildAgentId);
        writer.Write("boundRoleId", BoundRoleId);
        writer.Write("skillIds", SkillIds);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        base.ReadArchive(reader);
        ChildAgentId = reader.ReadGuid("childAgentId");
        var boundRoleId = reader.ReadNullableString("boundRoleId");
        if (boundRoleId is not null)
            BoundRoleId = boundRoleId;
        SkillIds = reader.ReadNullableStringArray("skillIds");

        // 重建 LinkedCts
        LinkedCts.Dispose();
        LinkedCts = new CancellationTokenSource();
    }

    /// <inheritdoc />
    protected internal override void OnDestroy()
    {
        base.OnDestroy();
        LinkedCts.Dispose();
    }
}
