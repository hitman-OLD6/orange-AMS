using System.Text.Json.Nodes;

namespace Orange.Ams;

/// <summary>
/// SubAgent 后端定义——子 Agent 后端的框架级定义。
/// 持 BoundRoleId（绑定的 RoleId）+ DelegationConfigs（配置覆盖，黑板 JSON）。
/// 单例模式，BackendDefinitionRegistry 静态构造函数自动注册。
/// </summary>
public sealed class SubAgentBackendDefinition : BackendDefinition
{
    public static SubAgentBackendDefinition Instance { get; } = new();
    private SubAgentBackendDefinition() { }

    public override string TypeId => "SubAgentBackend";
    public override string Name => "子 Agent 后端";
    public override string Description => "通用委托后端——创建子 Agent 执行委托，兼容旧路径。";

    /// <summary>
    /// 工厂方法——创建 SubAgentBackendModule 实例。
    /// 从 BackendConfig 提取 SubAgentBackendConfig 的特有字段。
    /// </summary>
    public override DelegationBackendModule CreateBackendModule(
        Agent agent, string delegationId, string delegationTypeId, BackendConfig? config)
    {
        string boundRoleId;
        IReadOnlyDictionary<string, JsonObject>? delegationConfigs = null;

        if (config is SubAgentBackendConfig subConfig)
        {
            boundRoleId = subConfig.BoundRoleId;
            delegationConfigs = subConfig.DelegationConfigs;
        }
        else
        {
            throw new InvalidOperationException(
                $"委托类型 '{delegationTypeId}' 的 BackendConfig 为空，无法确定子 Agent Role");
        }

        var module = new SubAgentBackendModule(
            delegationId, delegationTypeId, boundRoleId, delegationConfigs);
        return module;
    }
}
