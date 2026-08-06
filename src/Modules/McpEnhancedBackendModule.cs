using System.Text.Json.Nodes;

using Orange.Ams.Serialization;

namespace Orange.Ams;

/// <summary>
/// MCP 增强后端模块 -- 继承 SubAgentBackendModule，追加 MCP/Skill 预装列表。
/// PreloadedMcpServerIds/PreloadedSkillIds 持久化到归档，读档时由 hook 重建 MCP 连接。
/// </summary>
public class McpEnhancedBackendModule : SubAgentBackendModule
{
    /// <summary>预装的 MCP Server ID 列表（持久化，读档时重建连接）。</summary>
    public string[]? PreloadedMcpServerIds { get; internal set; }

    /// <summary>预装的 Skill ID 列表（持久化）。</summary>
    public string[]? PreloadedSkillIds { get; internal set; }

    /// <summary>构造 MCP 增强后端模块。</summary>
    public McpEnhancedBackendModule(
        string delegationId,
        string delegationTypeId,
        string boundRoleId,
        IReadOnlyDictionary<string, JsonObject>? delegationConfigs = null,
        string? layerId = null)
        : base(delegationId, delegationTypeId, boundRoleId, delegationConfigs, layerId)
    {
    }

    /// <summary>读档用无参构造（反射创建空壳）。</summary>
    internal McpEnhancedBackendModule() : base() { }

    /// <summary>创建附着的 System：McpEnhancedBackendSystem。</summary>
    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        yield return new McpEnhancedBackendSystem(this, owner);
    }

    // ═══════════════════════════════════════════
    //  存档/读档 -- 追加 MCP/Skill 预装列表
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        base.WriteArchive(writer);
        writer.Write("preloadedMcpServerIds", PreloadedMcpServerIds);
        writer.Write("preloadedSkillIds", PreloadedSkillIds);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        base.ReadArchive(reader);
        PreloadedMcpServerIds = reader.ReadNullableStringArray("preloadedMcpServerIds");
        PreloadedSkillIds = reader.ReadNullableStringArray("preloadedSkillIds");
    }
}
