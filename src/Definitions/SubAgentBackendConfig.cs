using System.Text.Json.Nodes;

namespace Orange.Ams;

/// <summary>
/// SubAgent 后端配置——SubAgentBackend 的特有配置。
/// 持有 BoundRoleId（绑定的 Role）+ DelegationConfigs（委托定义级配置覆盖，黑板 JSON）。
/// OnChildAgentCreated 代码回调已移除（改由 DelegationDefinition.Hooks 承载，后续部分实现）。
/// </summary>
public class SubAgentBackendConfig : BackendConfig
{
    /// <summary>绑定的 RoleId——发起委托时由框架按此 ID 构造子 Agent 的 RoleModule。</summary>
    public required string BoundRoleId { get; init; }

    /// <summary>
    /// 该委托类型的配置覆盖（黑板 JSON，ADR 0029）——按 ModuleTypeId 分节的多模块覆盖字典。
    /// 子 Agent 创建时由 DelegationHandlerSystem 经 ConfigBase.CreateFromJson 转换后注入为 agent 级特例覆盖。
    /// null 表示无委托定义级配置覆盖。
    /// </summary>
    public IReadOnlyDictionary<string, JsonObject>? DelegationConfigs { get; init; }
}
