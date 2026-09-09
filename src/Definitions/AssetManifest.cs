namespace Orange.Ams;

/// <summary>
/// 版本/资产包清单——目录 manifest.json 的数据模型。
/// Kind = "version"（一次一个的激活资产包）| "package"（可热插拔资产包）。
/// Version = X.Y（X 框架兼容版本，Y 自由版本号）。
/// 仅声明 ID 列表；实际定义从 roles/ delegations/ reports/ prompts/ 目录加载。
/// </summary>
public sealed class AssetManifest
{
    /// <summary>资产包/版本唯一标识。</summary>
    public string Id { get; set; } = "";

    /// <summary>资产类型："version" | "package"。</summary>
    public string Kind { get; set; } = "package";

    /// <summary>名称。</summary>
    public string Name { get; set; } = "";

    /// <summary>版本号 X.Y（X 框架兼容版本，Y 自由版本号）。</summary>
    public string Version { get; set; } = "1.0";

    /// <summary>仅 version：可用于生成主 agent 的 Role 列表（入口 Role）。</summary>
    public List<string>? EntryRoles { get; set; }

    /// <summary>Role 定义 ID 列表。</summary>
    public List<string> Roles { get; set; } = new();

    /// <summary>委托定义 ID 列表。</summary>
    public List<string> Delegations { get; set; } = new();

    /// <summary>汇报定义 ID 列表。</summary>
    public List<string> Reports { get; set; } = new();

    /// <summary>提示词片段 ID 列表。</summary>
    public List<string> Prompts { get; set; } = new();

    /// <summary>tool 包 ID 列表（复用 ToolPackage 体系）。</summary>
    public List<string> Tools { get; set; } = new();
}
