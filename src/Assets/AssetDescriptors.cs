namespace Orange.Ams.Assets;

/// <summary>
/// 已安装版本/资产包的运行时描述（从 manifest + 目录扫描构造）。
/// 静态资产注册表条目——声明集合，随时可变；重载后生成运行时注册表。
/// </summary>
public sealed class AssetDescriptor
{
    /// <summary>资产清单（部分 1 已建）。</summary>
    public required AssetManifest Manifest { get; init; }

    /// <summary>资产根目录：.ams/versions/&lt;id&gt;/ 或 .ams/packages/&lt;id&gt;/。</summary>
    public required string RootDirectory { get; init; }

    /// <summary>Manifest.Version 解析结果（非法时为 (0,0)，由加载校验记录问题）。</summary>
    public AssetVersion Version => AssetVersion.TryParse(Manifest.Version, out var v) ? v : default;

    /// <summary>是否版本（Kind == "version"）。</summary>
    public bool IsVersion => string.Equals(Manifest.Kind, "version", StringComparison.OrdinalIgnoreCase);

    /// <summary>是否为入口 Role（manifest.EntryRoles 包含）。</summary>
    public bool IsEntryRole(string roleId)
        => Manifest.EntryRoles?.Contains(roleId) == true;
}
