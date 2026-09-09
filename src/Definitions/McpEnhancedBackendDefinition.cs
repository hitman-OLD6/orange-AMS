using System.Text.Json.Nodes;

using Orange.Ams.Systems;

namespace Orange.Ams;

/// <summary>
/// MCP 增强后端定义 -- 继承 BackendDefinition（非 SubAgentBackendDefinition）。
/// TypeId = "McpEnhancedBackend"。工厂方法从 McpEnhancedBackendConfig 提取 MCP/Skill IDs 创建服务。
/// 专用委托（Pattern 3）通过 config 指定 MCP IDs；通用拓展委托（Pattern 2）config 中不设置，由服务从 DelegationJson 解析。
/// </summary>
public sealed class McpEnhancedBackendDefinition : BackendDefinition
{
    public static McpEnhancedBackendDefinition Instance { get; } = new();
    private McpEnhancedBackendDefinition() { }

    public override string TypeId => "McpEnhancedBackend";
    public override string Name => "MCP 增强后端";
    public override string Description => "继承 SubAgentBackend，自动为子 Agent 预装 MCP Server 和 Skill。";

    /// <summary>
    /// 工厂方法 -- 从 McpEnhancedBackendConfig 提取全部字段创建 McpEnhancedDelegationService。
    /// </summary>
    public override IDelegationService? CreateDelegationService(
        Agent agent, string delegationId, string delegationTypeId, BackendConfig? config, DelegationRequest request)
    {
        string boundRoleId;
        IReadOnlyDictionary<string, JsonObject>? delegationConfigs = null;
        string[]? mcpServerIds = null;
        string[]? skillIds = null;

        if (config is McpEnhancedBackendConfig mcpConfig)
        {
            boundRoleId = mcpConfig.BoundRoleId;
            delegationConfigs = mcpConfig.DelegationConfigs;
            mcpServerIds = mcpConfig.McpServerIds;
            skillIds = mcpConfig.SkillIds;
        }
        else if (config is SubAgentBackendConfig subConfig)
        {
            boundRoleId = subConfig.BoundRoleId;
            delegationConfigs = subConfig.DelegationConfigs;
        }
        else
        {
            throw new InvalidOperationException(
                $"委托类型 '{delegationTypeId}' 的 BackendConfig 为空，无法确定子 Agent Role");
        }

        return new McpEnhancedDelegationService(
            agent, delegationId, delegationTypeId, boundRoleId, delegationConfigs, mcpServerIds, skillIds, request);
    }
}
