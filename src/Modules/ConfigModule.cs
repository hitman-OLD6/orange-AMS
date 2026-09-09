using System.Text.Json.Nodes;

using Orange.Ams.Config;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;

namespace Orange.Ams;

/// <summary>
/// 配置模块——核心模块，**层级合并配置快照视图**（ADR 0029）。
/// 持合并后的配置字典（按 InstanceId 分节，外部只读）+ agent 级特例覆盖。
/// 属性（WorkspaceRoot/DefaultToolTimeout）转发到快照取值，工具访问路径不变。
/// 配置获取由附着的 ConfigSystem 负责（不主动获取）。合并延迟到 Agent 构造末尾。
/// </summary>
public sealed class ConfigModule : CoreModuleBase
{
    /// <summary>按 InstanceId 分节的最终合并配置（外部只读，由 ConfigSystem 合并填充）。</summary>
    private readonly Dictionary<string, ConfigBase> _configs = new();

    /// <summary>agent 级特例覆盖（按 ModuleTypeId 分节，最高优先级）。</summary>
    private readonly Dictionary<string, ConfigBase> _agentOverrides = new();

    /// <summary>配置机制（强类型属性，CreateSystems 时填充）。</summary>
    public ConfigSystem? ConfigSystem { get; private set; }

    /// <summary>
    /// Workspace 根路径（转发配置原始值，不归一化——归一化由消费方工具自行 GetFullPath）。
    /// 快照未就绪或值为空时返回 exe 目录（AppContext.BaseDirectory，
    /// 与 app 层 Environment.ResolveWorkspaceRoot 回退基一致，路径边界裁定 2026-08-09）。
    /// </summary>
    public string WorkspaceRoot
    {
        get
        {
            if (TryGetOwnConfig(out var cfg) && cfg!.ContainsKey("workspaceRoot"))
            {
                var root = cfg.Get<string>("workspaceRoot");
                if (!string.IsNullOrWhiteSpace(root))
                    return root;
            }
            return Path.GetFullPath(AppContext.BaseDirectory);
        }
    }

    /// <summary>
    /// 全局默认工具超时（ADR 0024，默认 60s）。
    /// 转发到自身 InstanceId 的 ConfigBase 取值；快照未就绪时返回 60s。
    /// </summary>
    public TimeSpan DefaultToolTimeout
    {
        get
        {
            if (TryGetOwnConfig(out var cfg) && cfg!.ContainsKey("defaultToolTimeout"))
                return TimeSpan.FromSeconds(cfg.Get<double>("defaultToolTimeout", 60));
            return TimeSpan.FromSeconds(60);
        }
    }

    /// <summary>
    /// 默认委托超时（默认 30 分钟）。
    /// 委托类工具（SubmitDelegation/LoadAgentArchive/SubmitInquiry）的超时。
    /// 转发到自身 InstanceId 的 ConfigBase 取值；快照未就绪时返回 30 分钟。
    /// </summary>
    public TimeSpan DefaultDelegationTimeout
    {
        get
        {
            if (TryGetOwnConfig(out var cfg) && cfg!.ContainsKey("defaultDelegationTimeout"))
                return TimeSpan.FromSeconds(cfg.Get<double>("defaultDelegationTimeout", 1800));
            return TimeSpan.FromMinutes(30);
        }
    }

    /// <summary>
    /// 默认请求级超时（默认 600s）。
    /// RunFlowSystem 在无 IRequestCancellationTokenContributor 时用作兜底超时。
    /// 转发到自身 InstanceId 的 ConfigBase 取值；快照未就绪时返回 600s。
    /// </summary>
    public TimeSpan DefaultRequestTimeout
    {
        get
        {
            if (TryGetOwnConfig(out var cfg) && cfg!.ContainsKey("defaultRequestTimeout"))
                return TimeSpan.FromSeconds(cfg.Get<double>("defaultRequestTimeout", 600));
            return TimeSpan.FromSeconds(600);
        }
    }

    /// <summary>
    /// 反思状态（R9，P14 裁决）：agent 级全局参数，控制提示词提供模块切换"反思状态"注入
    /// （注入片段附带元数据包装）。默认 false，四层配置可覆盖（"reflectionMode"）。
    /// </summary>
    public bool ReflectionMode
    {
        get
        {
            if (TryGetOwnConfig(out var cfg) && cfg!.ContainsKey("reflectionMode"))
                return cfg.Get<bool>("reflectionMode", false);
            return false;
        }
    }

    /// <summary>
    /// 启用文件窗口（ADR 0042，默认 false）：控制"窗口化 vs 直接阅读"二选一。
    /// true 启用 file-window 包（窗口）、排除 file-read 包；false 反之。四层配置可覆盖。
    /// 由 ToolRegistryModule 在 agent 新建时惰性冻结（首次可见性计算时拉取），agent 生命周期内不变。
    /// </summary>
    public bool EnableFileWindow
    {
        get
        {
            if (TryGetOwnConfig(out var cfg) && cfg!.ContainsKey("enableFileWindow"))
                return cfg.Get<bool>("enableFileWindow", false);
            return false;
        }
    }

    /// <summary>
    /// 项目模式（框架级全局开关）：开启时向所有 agent 注入工作区模块。
    /// 默认 false，由配置文件（orange-config.json）"projectMode" 设定。
    /// 工作区模块自身不读取此开关（注册时机由 Agent 构造统一控制）。
    /// </summary>
    public bool ProjectMode
    {
        get
        {
            if (TryGetOwnConfig(out var cfg) && cfg!.ContainsKey("projectMode"))
                return cfg.Get<bool>("projectMode", false);
            return false;
        }
    }

    /// <summary>创建配置模块。合并由 ConfigSystem 在 Agent 构造末尾触发。</summary>
    public ConfigModule() { }

    /// <summary>创建附着的 System：ConfigSystem（不立即合并，合并延迟到 Agent 构造末尾）。</summary>
    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        ConfigSystem = new ConfigSystem(this, owner);
        yield return ConfigSystem;
    }

    // ═══════════════════════════════════════════
    //  配置查询（外部只读）
    // ═══════════════════════════════════════════

    /// <summary>按模块实例 ID 查合并配置。</summary>
    public TConfig? Get<TConfig>(string instanceId) where TConfig : ConfigBase
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        return _configs.TryGetValue(instanceId, out var cfg) ? cfg as TConfig : null;
    }

    /// <summary>按模块类型查第一个匹配实例的配置（便捷方法）。</summary>
    public TConfig? GetByModuleType<TConfig>(string moduleTypeId) where TConfig : ConfigBase
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleTypeId);
        foreach (var cfg in _configs.Values)
        {
            if (cfg.ModuleTypeId == moduleTypeId)
                return cfg as TConfig;
        }
        return null;
    }

    /// <summary>按 InstanceId 查合并配置（基类返回）。</summary>
    public ConfigBase? GetByInstanceId(string instanceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        return _configs.TryGetValue(instanceId, out var cfg) ? cfg : null;
    }

    // ═══════════════════════════════════════════
    //  ConfigSystem 合并接口（internal）
    // ═══════════════════════════════════════════

    /// <summary>接收 ConfigSystem 合并结果，替换 _configs。</summary>
    internal void ApplyMergedConfigs(Dictionary<string, ConfigBase> merged)
    {
        _configs.Clear();
        foreach (var (id, cfg) in merged)
            _configs[id] = cfg;
    }

    /// <summary>设置 agent 级特例覆盖（供 ConfigSystem 合并时使用 / DelegationHandlerSystem 注入委托定义级配置）。</summary>
    internal void SetAgentOverride(string moduleTypeId, ConfigBase config)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleTypeId);
        ArgumentNullException.ThrowIfNull(config);
        _agentOverrides[moduleTypeId] = config;
    }

    /// <summary>获取 agent 级特例覆盖（供 ConfigSystem 合并时使用）。</summary>
    internal ConfigBase? GetAgentOverride(string moduleTypeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleTypeId);
        return _agentOverrides.TryGetValue(moduleTypeId, out var cfg) ? cfg : null;
    }

    /// <summary>获取所有 agent 级特例覆盖（供归档序列化）。</summary>
    internal IReadOnlyDictionary<string, ConfigBase> AllAgentOverrides => _agentOverrides;

    /// <summary>获取所有合并配置（供归档序列化）。</summary>
    internal IReadOnlyDictionary<string, ConfigBase> AllConfigs => _configs;

    // ═══════════════════════════════════════════
    //  私有辅助
    // ═══════════════════════════════════════════

    /// <summary>尝试获取自身 InstanceId 对应的合并配置。</summary>
    private bool TryGetOwnConfig(out ConfigBase? cfg)
    {
        // InstanceId 需要 Owner，未注册时返回 false
        if (Owner is null)
        {
            cfg = null;
            return false;
        }
        return _configs.TryGetValue(InstanceId, out cfg);
    }

    // ═══════════════════════════════════════════
    //  归档读写（序列化整个 _configs 字典 + _agentOverrides）
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        // 序列化 _configs（key=InstanceId，value=ConfigBase.Serialize()）
        var configsObj = new JsonObject();
        foreach (var (instanceId, cfg) in _configs)
        {
            configsObj[instanceId] = cfg.Serialize();
        }
        writer.Write("configs", configsObj);

        // 序列化 _agentOverrides（key=ModuleTypeId，value=ConfigBase.Serialize()）
        var overridesObj = new JsonObject();
        foreach (var (moduleTypeId, cfg) in _agentOverrides)
        {
            overridesObj[moduleTypeId] = cfg.Serialize();
        }
        writer.Write("agentOverrides", overridesObj);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        // 读取 _configs（ConfigBase.CreateFromJson 重建）
        _configs.Clear();
        if (reader.ReadObject("configs") is { } configsObj)
        {
            foreach (var (instanceId, value) in configsObj)
            {
                if (value is JsonObject cfgData)
                {
                    // 从 ConfigBase 黑板字典模式重建（moduleTypeId 存储在配置数据中或用 InstanceId 推断）
                    var moduleTypeId = ExtractModuleTypeId(instanceId);
                    var cfg = ConfigBase.CreateFromJson(moduleTypeId, cfgData);
                    _configs[instanceId] = cfg;
                }
            }
        }

        // 读取 _agentOverrides
        _agentOverrides.Clear();
        if (reader.ReadObject("agentOverrides") is { } overridesObj)
        {
            foreach (var (moduleTypeId, value) in overridesObj)
            {
                if (value is JsonObject cfgData)
                {
                    var cfg = ConfigBase.CreateFromJson(moduleTypeId, cfgData);
                    _agentOverrides[moduleTypeId] = cfg;
                }
            }
        }
    }

    /// <summary>从 InstanceId（格式 {agentId:N}/{ModuleTypeId}/{guid前8位}）提取 ModuleTypeId。</summary>
    private static string ExtractModuleTypeId(string instanceId)
    {
        var parts = instanceId.Split('/');
        return parts.Length >= 2 ? parts[1] : instanceId;
    }
}
