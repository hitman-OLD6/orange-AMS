using System.Text.Json.Nodes;

using Orange.Ams.Mcp;
using Orange.Ams.Skills;
using Orange.Ams.Tools;

namespace Orange.Ams.Systems;

/// <summary>
/// MCP 增强委托后端服务——继承 SubAgentDelegationService，覆写 virtual hook 自动加载 MCP/Skill。
/// Pattern 2（通用拓展委托）：从 DelegationJson 解析 McpServerIds/SkillIds。
/// Pattern 3（专用委托）：从 PreloadedMcpServerIds/PreloadedSkillIds（config 填充）获取。
/// </summary>
public sealed class McpEnhancedDelegationService : SubAgentDelegationService
{
    /// <summary>预装的 MCP Server ID 列表。</summary>
    public string[]? PreloadedMcpServerIds { get; set; }

    /// <summary>预装的 Skill ID 列表。</summary>
    public string[]? PreloadedSkillIds { get; set; }

    public McpEnhancedDelegationService(
        Agent owner,
        string delegationId,
        string delegationTypeId,
        string boundRoleId,
        IReadOnlyDictionary<string, JsonObject>? delegationConfigs,
        string[]? mcpServerIds,
        string[]? skillIds,
        DelegationRequest request)
        : base(owner, delegationId, delegationTypeId, boundRoleId, delegationConfigs, request)
    {
        PreloadedMcpServerIds = mcpServerIds;
        PreloadedSkillIds = skillIds;
    }

    /// <summary>子 Agent 就绪后加载 MCP Server 和 Skill。</summary>
    protected override async Task OnChildAgentReadyAsync(Agent childAgent, CancellationToken ct)
    {
        // Pattern 2 路径：Preloaded 为空时从 DelegationJson 解析
        if (PreloadedMcpServerIds is null or { Length: 0 } ||
            PreloadedSkillIds is null or { Length: 0 })
        {
            var (parsedMcpIds, parsedSkillIds) = ParseDelegationJson(DelegationJson);
            if (PreloadedMcpServerIds is null or { Length: 0 })
                PreloadedMcpServerIds = parsedMcpIds;
            if (PreloadedSkillIds is null or { Length: 0 })
                PreloadedSkillIds = parsedSkillIds;
        }

        if (PreloadedMcpServerIds is { Length: > 0 } mcpIds)
        {
            foreach (var serverId in mcpIds)
            {
                try
                {
                    await McpLoader.LoadAsync(childAgent, serverId, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    var detail = ex.ToString();
                    if (detail.Length > 1200) detail = detail[..1200] + "...";
                    Console.Error.WriteLine($"[McpEnhancedDelegationService] 预装 MCP Server '{serverId}' 失败: {detail}");
                }
            }
        }

        if (PreloadedSkillIds is { Length: > 0 } skillIds)
        {
            foreach (var skillId in skillIds)
            {
                try
                {
                    await LoadSkillAsync(childAgent, skillId, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[McpEnhancedDelegationService] 预装 Skill '{skillId}' 失败: {ex.Message}");
                }
            }
        }
    }

    /// <summary>子 Agent 从归档恢复后重建 MCP 连接。SkillModule 已从归档恢复，不需重新加载。</summary>
    protected override async Task OnChildAgentRestoredAsync(Agent childAgent, CancellationToken ct)
    {
        if (PreloadedMcpServerIds is not { Length: > 0 } mcpIds)
            return;

        foreach (var serverId in mcpIds)
        {
            try
            {
                await McpLoader.LoadAsync(childAgent, serverId, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[McpEnhancedDelegationService] 重建 MCP Server '{serverId}' 连接失败: {ex.Message}");
            }
        }
    }

    /// <summary>从 DelegationJson 解析 McpServerIds 和 SkillIds（Pattern 2 路径）。</summary>
    private static (string[]? mcpIds, string[]? skillIds) ParseDelegationJson(string json)
    {
        try
        {
            var node = JsonNode.Parse(json);
            if (node is null)
                return (null, null);

            string[]? mcpIds = null;
            string[]? skillIds = null;

            if (node["mcpServerIds"] is JsonArray mcpArray)
                mcpIds = mcpArray.Select(v => v?.GetValue<string>() ?? "").Where(s => !string.IsNullOrEmpty(s)).ToArray();

            if (node["skillIds"] is JsonArray skillArray)
                skillIds = skillArray.Select(v => v?.GetValue<string>() ?? "").Where(s => !string.IsNullOrEmpty(s)).ToArray();

            return (mcpIds, skillIds);
        }
        catch
        {
            return (null, null);
        }
    }

    /// <summary>预装 Skill 到子 Agent：复用 SkillRegistry.LoadIntoAgentAsync 统一路径。</summary>
    private static async Task LoadSkillAsync(Agent childAgent, string skillId, CancellationToken ct)
    {
        var loaded = await SkillRegistry.LoadIntoAgentAsync(childAgent, skillId, ct).ConfigureAwait(false);
        if (!loaded)
        {
            Console.Error.WriteLine($"[McpEnhancedDelegationService] Skill '{skillId}' 不存在（文件型和 MCP 型均未找到）");
        }
    }
}
