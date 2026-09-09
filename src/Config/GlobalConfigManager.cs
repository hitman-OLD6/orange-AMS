using System.Text.Json.Nodes;

namespace Orange.Ams.Config;

/// <summary>
/// 全局配置管理器——项目级静态配置管理器（ADR 0029）。
/// 加载框架级配置文件，按 ModuleTypeId 分节提供查询。唯一文件源。
/// 独立于 app（类似 AgentRegistry/RoleDefinitionRegistry），只存框架级配置。
/// 静态构造不自动加载——由 app.Initialize 显式调 Load。
/// </summary>
public static class GlobalConfigManager
{
    /// <summary>框架级配置分节（ModuleTypeId → 配置 JsonObject）。</summary>
    private static Dictionary<string, JsonObject> s_sections = new();

    /// <summary>已加载的配置文件路径。</summary>
    private static string? s_configFilePath;

    /// <summary>是否已加载。</summary>
    private static bool s_isLoaded;

    /// <summary>是否已加载（外部只读）。</summary>
    public static bool IsLoaded => s_isLoaded;

    /// <summary>已加载的配置文件路径（未加载时 null）。</summary>
    public static string? ConfigFilePath => s_configFilePath;

    /// <summary>重置全部静态状态（测试清理用）。</summary>
    internal static void Reset()
    {
        s_sections = new();
        s_configFilePath = null;
        s_isLoaded = false;
    }

    /// <summary>
    /// 读文件 → 构建分节：默认配置表为基底 + 文件节覆盖。
    /// 文件不存在时仅默认配置表（基于已注册配置类型默认工厂生成）。
    /// </summary>
    public static void Load(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        s_configFilePath = filePath;
        Reload();
    }

    /// <summary>
    /// 重新从 s_configFilePath 加载文件刷新 s_sections。
    /// 未加载过（s_configFilePath 为 null）时抛异常。
    /// 分节构建 = 默认配置表（基底）+ 文件节（覆盖同键）；文件缺节由默认表补齐。
    /// </summary>
    public static void Reload()
    {
        if (s_configFilePath is null)
            throw new InvalidOperationException("尚未加载配置文件，无法 Reload");

        var sections = BuildDefaultSections();

        var root = ConfigJsonIO.LoadFile(s_configFilePath);
        if (root is not null)
        {
            foreach (var (key, value) in root)
            {
                if (value is not JsonObject section)
                    continue;

                // 节内浅合并：文件节键覆盖默认节同键；默认节独有键保留（默认配置表为基底）。
                // DeepClone：JsonNode 有父节点归属约束，不能直接把文件节子节点移入默认节。
                if (sections.TryGetValue(key, out var defaultSection))
                {
                    foreach (var (k, v) in section)
                        defaultSection[k] = v?.DeepClone();
                }
                else
                {
                    sections[key] = (JsonObject)section.DeepClone();
                }
            }
        }

        s_sections = sections;
        s_isLoaded = true;
    }

    /// <summary>
    /// 构建默认配置表：遍历已注册配置类型 → 默认工厂创建实例 → Serialize 默认节。
    /// 未注册任何类型时返回空字典。
    /// </summary>
    private static Dictionary<string, JsonObject> BuildDefaultSections()
    {
        var sections = new Dictionary<string, JsonObject>();
        foreach (var moduleTypeId in ConfigBase.GetRegisteredTypeIds())
        {
            var defaultConfig = ConfigBase.CreateFromJson(moduleTypeId, null);
            sections[moduleTypeId] = defaultConfig.Serialize();
        }
        return sections;
    }

    /// <summary>返回指定模块类型的框架级配置分节。不存在返回 null。</summary>
    public static JsonObject? GetSection(string moduleTypeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleTypeId);
        return s_sections.TryGetValue(moduleTypeId, out var section) ? section : null;
    }

    /// <summary>
    /// 取分节 → 调 target.Deserialize 填充。
    /// 分节不存在则不填充（target 保持默认值）。
    /// </summary>
    public static void GetConfig(string moduleTypeId, ConfigBase target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleTypeId);
        ArgumentNullException.ThrowIfNull(target);

        var section = GetSection(moduleTypeId);
        if (section is null)
            return; // 分节不存在，target 保持默认值

        target.Deserialize(section);
    }

    /// <summary>
    /// 注册配置类型 + 默认值工厂。委托给 ConfigBase.RegisterType（共用注册表）。
    /// 供 GenerateTemplate 遍历生成默认占位配置文件。
    /// </summary>
    public static void RegisterConfigType(string moduleTypeId, Func<ConfigBase> defaultFactory)
    {
        ConfigBase.RegisterType(moduleTypeId, defaultFactory);
    }

    /// <summary>
    /// 生成默认占位配置文件：默认配置表 → 写文件。
    /// 未注册任何类型时生成空 JSON 对象。
    /// </summary>
    public static void GenerateTemplate(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var root = new JsonObject();
        foreach (var (moduleTypeId, section) in BuildDefaultSections())
        {
            root[moduleTypeId] = section;
        }

        ConfigJsonIO.SaveFile(filePath, root);
    }
}
