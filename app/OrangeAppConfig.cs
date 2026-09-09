namespace Orange.Ams.App;

using Orange.Ams.Config;

/// <summary>
/// 框架级配置子类（ConfigBase 子类，ADR 0029）。
/// 强类型字段对应 ConfigModule 的 ModuleTypeId="ConfigModule" 节。
/// OrangeApp.Initialize 时从此读取框架运行参数设置到对应模块。
/// 不覆写 WriteConfig/ReadConfig——纯靠基类黑板字典模式 I/O（ADR 0029 review Q1 修正：
/// 覆写不调 base 会导致归档往返丢失非已知字段）。
/// </summary>
public sealed class OrangeAppConfig : ConfigBase
{
    /// <summary>ConfigModule 的 ModuleTypeId（OrangeAppConfig 覆盖的模块类型标识）。</summary>
    public const string ConfigModuleTypeId = "ConfigModule";

    /// <summary>
    /// 默认配置实例（默认数据在此填写）。
    /// 供默认配置表/模板生成使用；注册工厂应使用 <see cref="CreateDefaultInstance"/> 创建副本，
    /// 避免共享实例被 Deserialize 污染。
    /// </summary>
    public static OrangeAppConfig Default { get; } = CreateDefaultInstance();

    /// <summary>创建含默认数据的配置实例（注册工厂使用，每次返回新实例）。</summary>
    internal static OrangeAppConfig CreateDefaultInstance()
    {
        var cfg = new OrangeAppConfig();
        // 路径类配置留空：运行时由 Environment 动态回退 exe 目录（AppContext.BaseDirectory）。
        // 不烘焙绝对路径到模板——保证 exe 任意移动后功能不变（路径边界裁定 2026-08-09）。
        cfg.Set("workspaceRoot", "");
        cfg.Set("amsRootDirectory", "");
        cfg.Set("enableStreaming", false);
        cfg.Set("archiveStorePath", "");
        cfg.Set("defaultToolTimeout", 60.0);
        cfg.Set("defaultDelegationTimeout", 1800.0);
        cfg.Set("enableGrillMode", false);
        cfg.Set("enableFollowMode", false);
        cfg.Set("enableFileWindow", false);
        cfg.Set("projectMode", false);
        cfg.Set("webProxy", "");
        cfg.Set("activeVersion", "");
        cfg.Set("strictAssetMode", false);
        cfg.Set("assetRegistryPath", ".ams/asset-registry.json");
        return cfg;
    }

    /// <summary>工作区根路径。</summary>
    public string WorkspaceRoot
    {
        get => Get<string>("workspaceRoot") ?? "";
        set => Set("workspaceRoot", value);
    }

    /// <summary>AMS 根目录（ai-services 的父目录，LoadFromDirectory 的参数）。</summary>
    public string AmsRootDirectory
    {
        get => Get<string>("amsRootDirectory") ?? "";
        set => Set("amsRootDirectory", value);
    }

    /// <summary>是否启用流式输出。</summary>
    public bool EnableStreaming
    {
        get => Get<bool>("enableStreaming");
        set => Set("enableStreaming", value);
    }

    /// <summary>存档存储路径。</summary>
    public string ArchiveStorePath
    {
        get => Get<string>("archiveStorePath") ?? "";
        set => Set("archiveStorePath", value);
    }

    /// <summary>默认工具超时（秒）。</summary>
    public double DefaultToolTimeout
    {
        get => Get<double>("defaultToolTimeout", 60);
        set => Set("defaultToolTimeout", value);
    }

    /// <summary>默认委托超时（秒）。委托类工具（SubmitDelegation/LoadAgentArchive/SubmitInquiry）的超时，默认 900 秒（15 分钟）。</summary>
    public double DefaultDelegationTimeout
    {
        get => Get<double>("defaultDelegationTimeout", 900);
        set => Set("defaultDelegationTimeout", value);
    }

    /// <summary>是否启用 grill 模式（初始化 DocManagerModule）。</summary>
    public bool EnableGrillMode
    {
        get => Get<bool>("enableGrillMode");
        set => Set("enableGrillMode", value);
    }

    /// <summary>是否启用跟随模式（UI 直播追踪：委托发起自动选中/汇报后重选）。</summary>
    public bool EnableFollowMode
    {
        get => Get<bool>("enableFollowMode");
        set => Set("enableFollowMode", value);
    }

    /// <summary>启用文件窗口：开启时可见 file-window 包（窗口化阅读）、排除 file-read 包（直接阅读）；关闭时反之。默认 false（ADR 0042）。</summary>
    public bool EnableFileWindow
    {
        get => Get<bool>("enableFileWindow");
        set => Set("enableFileWindow", value);
    }

    /// <summary>项目模式：开启时向所有 agent 注入工作区模块（根目录信息 + 按 role 声明注入工作区文档）。默认 false。</summary>
    public bool ProjectMode
    {
        get => Get<bool>("projectMode");
        set => Set("projectMode", value);
    }

    /// <summary>可选 HTTP 代理地址（联网搜索/抓取工具使用，如 http://127.0.0.1:7890）。空字符串表示不启用。</summary>
    public string WebProxy
    {
        get => Get<string>("webProxy") ?? "";
        set => Set("webProxy", value);
    }

    /// <summary>激活版本 ID（.ams/versions/ 下的版本目录名）。空 = 未指定（取已安装版本列表默认）。</summary>
    public string ActiveVersion
    {
        get => Get<string>("activeVersion") ?? "";
        set => Set("activeVersion", value);
    }

    /// <summary>严格资产模式：开启时资产 X.Y 与当前不同即要求重启；关闭时 X 相同即合并加载。</summary>
    public bool StrictAssetMode
    {
        get => Get<bool>("strictAssetMode");
        set => Set("strictAssetMode", value);
    }

    /// <summary>资产包注册表 JSON 路径（相对 workspaceRoot）。默认 ".ams/asset-registry.json"。</summary>
    public string AssetRegistryPath
    {
        get => Get<string>("assetRegistryPath") ?? "";
        set => Set("assetRegistryPath", value);
    }

    public OrangeAppConfig() : base(ConfigModuleTypeId) { }
}
