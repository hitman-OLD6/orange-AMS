using Orange.Ams.Config;

namespace Orange.Ams.Systems;

/// <summary>
/// 配置机制——附着于 <see cref="ConfigModule"/>，负责合并四层配置填充 ConfigModule 字典（ADR 0029）。
/// 合并四层（覆盖优先级从宽到窄）：
///   框架级（GlobalConfigManager）→ 任务级（TaskConfigModule 向上搜索 agent 树）
///   → Role/委托定义级（内联 ConfigBase）→ agent 级特例（ConfigModule._agentOverrides）。
/// 合并分两阶段：
///   阶段 1 InitialMerge——Agent 构造末尾触发（核心三层：框架+Role+agent 级，任务级此时不可用）。
///   阶段 2 Remerge——普通模块注册后触发（TaskConfigModule/DelegationModule 注册后，任务级层可用）。
/// 读档模式跳过 InitialMerge（用内联快照），但 Remerge 仍可用于读档后刷新。
/// </summary>
public sealed class ConfigSystem : SystemBase
{
    private readonly ConfigModule _host;

    /// <summary>宿主模块。</summary>
    new internal ConfigModule Host => _host;

    public ConfigSystem(ConfigModule host, Agent owner) : base(host, owner)
    {
        _host = host;
    }

    /// <summary>
    /// 首次合并（Agent 构造末尾由框架触发）。
    /// 此时核心模块已注册但普通模块（TaskConfigModule/DelegationModule）尚未注册，
    /// 任务级层（SearchTaskConfig）可能返回 null——后续普通模块注册后调 Remerge 补合并。
    /// </summary>
    internal void InitialMerge()
    {
        MergeAll();
    }

    /// <summary>
    /// 重新合并——普通模块注册后触发（TaskConfigModule/DelegationModule 注册后，任务级层可用）。
    /// 也可用于 GlobalConfigManager.Reload 后刷新。
    /// 幂等：可多次调用，每次重新遍历所有模块合并四层。
    /// </summary>
    public void Remerge()
    {
        MergeAll();
    }

    /// <summary>
    /// 遍历 Owner 所有模块（按 InstanceId），对每个模块按其 ModuleTypeId 合并四层配置，
    /// 合并结果存入 _host._configs（按 InstanceId）。
    /// </summary>
    private void MergeAll()
    {
        var merged = new Dictionary<string, ConfigBase>();

        foreach (var module in Owner.AllModules)
        {
            if (module is not ModuleBase moduleBase)
                continue;

            var moduleTypeId = moduleBase.ModuleTypeId;
            var instanceId = moduleBase.InstanceId;

            // a. 框架级基底
            var config = CreateFrameworkConfig(moduleTypeId);

            // b. 任务级覆盖（依赖 TaskConfigModule + DelegationModule，可能在首次合并时不可用）
            var taskConfig = SearchTaskConfig(moduleTypeId);
            if (taskConfig is not null)
                config.MergeFrom(taskConfig);

            // c. Role 级覆盖（从 RoleDefinition 内联配置取）
            var roleConfig = GetRoleConfig(moduleTypeId);
            if (roleConfig is not null)
                config.MergeFrom(roleConfig);

            // d. agent 级特例覆盖（最高优先级）
            var agentOverride = _host.GetAgentOverride(moduleTypeId);
            if (agentOverride is not null)
                config.MergeFrom(agentOverride);

            merged[instanceId] = config;
        }

        _host.ApplyMergedConfigs(merged);
    }

    /// <summary>
    /// 从全局配置管理器取框架级配置分节，创建 ConfigBase 实例并 Deserialize 填充。
    /// 分节不存在时创建空配置（基类黑板字典模式）。
    /// </summary>
    private static ConfigBase CreateFrameworkConfig(string moduleTypeId)
    {
        var section = GlobalConfigManager.GetSection(moduleTypeId);
        return ConfigBase.CreateFromJson(moduleTypeId, section);
    }

    /// <summary>
    /// 向上搜索 agent 树取任务级配置覆盖：
    /// 1. Owner.GetModule&lt;TaskConfigModule&gt;() 取本 agent 任务配置
    /// 2. 有 → 按 moduleTypeId 取任务级配置；无 → 继续
    /// 3. Owner.GetModule&lt;DelegationModule&gt;() 取父 AgentId
    /// 4. 有父 → AgentRegistry.Get(parentId) → 递归 SearchTaskConfig
    /// 5. 无父（根 agent）→ 返回 null
    /// </summary>
    internal ConfigBase? SearchTaskConfig(string moduleTypeId)
    {
        // 本 agent 的 TaskConfigModule
        var taskConfigModule = Owner.GetModule<TaskConfigModule>();
        if (taskConfigModule is not null)
        {
            var config = taskConfigModule.GetConfig(moduleTypeId);
            if (config is not null)
                return config;
        }

        // 向上搜索父 agent（经 DelegationModule.ParentAgentId）
        var delegationModule = Owner.GetModule<DelegationModule>();
        if (delegationModule is not null)
        {
            var parentAgent = AgentRegistry.Get(delegationModule.ParentAgentId);
            if (parentAgent is not null && !parentAgent.IsDestroyed)
            {
                var parentConfigSystem = parentAgent.Config?.ConfigSystem;
                if (parentConfigSystem is not null)
                    return parentConfigSystem.SearchTaskConfig(moduleTypeId);
            }
        }

        return null; // 根 agent，无任务级覆盖
    }

    /// <summary>
    /// 从 Owner.Role 的 RoleDefinition 取内联 ConfigBase（按 moduleTypeId 匹配）。
    /// RoleDefinition.RoleConfigs 是按 ModuleTypeId 分节的黑板 JSON 字典，经 ConfigBase.CreateFromJson 转换。
    /// </summary>
    private ConfigBase? GetRoleConfig(string moduleTypeId)
    {
        var roleConfigs = Owner.Role?.RoleDefinition?.RoleConfigs;
        if (roleConfigs is null)
            return null;

        return roleConfigs.TryGetValue(moduleTypeId, out var configJson)
            ? ConfigBase.CreateFromJson(moduleTypeId, configJson)
            : null;
    }

    /// <summary>重新合并（GlobalConfigManager.Reload 后由 OrangeApp.ReloadConfig 调用）。</summary>
    public void Reload()
    {
        Remerge();
    }
}
