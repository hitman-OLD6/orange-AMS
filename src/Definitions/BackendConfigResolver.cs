using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orange.Ams;

/// <summary>
/// 委托定义 BackendConfigJson → 具体配置类的反序列化器。
/// 按 BackendDefinitionId 映射到具体配置类型并反序列化。
/// 未知后端 ID / 配置为 null → 返回 null。
/// </summary>
public static class BackendConfigResolver
{
    /// <summary>
    /// 按后端 TypeId 反序列化 BackendConfigJson 为具体配置类实例。
    /// 映射：SubAgentBackend→SubAgentBackendConfig, McpEnhancedBackend→McpEnhancedBackendConfig,
    /// PhasedPlanningBackend/ProjectPlannerBackend/TestProjectPlannerBackend→PhasedPlanningBackendConfig,
    /// InternalDelegationBackend→InternalDelegationBackendConfig。
    /// 未知后端 ID / 配置为 null → 返回 null。
    /// </summary>
    public static BackendConfig? Resolve(string backendDefinitionId, JsonObject? configJson)
    {
        if (string.IsNullOrWhiteSpace(backendDefinitionId) || configJson is null)
            return null;

        var configType = backendDefinitionId switch
        {
            "SubAgentBackend" => typeof(SubAgentBackendConfig),
            "McpEnhancedBackend" => typeof(McpEnhancedBackendConfig),
            "PhasedPlanningBackend" => typeof(PhasedPlanningBackendConfig),
            // 多阶段后端定义（继承 PhasedPlanningBackendDefinition），同用 PhasedPlanningBackendConfig
            "ProjectPlannerBackend" => typeof(PhasedPlanningBackendConfig),
            "TestProjectPlannerBackend" => typeof(PhasedPlanningBackendConfig),
            "InternalDelegationBackend" => typeof(InternalDelegationBackendConfig),
            _ => null,
        };

        if (configType is null)
            return null;

        return (BackendConfig?)JsonSerializer.Deserialize(configJson, configType, DefinitionsJsonOptions.Options);
    }
}
