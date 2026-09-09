namespace Orange.Ams.Assets;

/// <summary>
/// 资产版本号（X.Y）：X = 框架引擎兼容版本（须与 <see cref="AssetFramework.Version"/> 一致），
/// Y = 自由版本号（套件 ID/版本名）。
/// </summary>
public readonly record struct AssetVersion(int Major, int Minor)
{
    /// <summary>解析 "X.Y" 版本号。非法格式抛 <see cref="FormatException"/>。</summary>
    public static AssetVersion Parse(string version)
        => TryParse(version, out var result)
            ? result
            : throw new FormatException($"资产版本号格式非法：'{version}'（应为 X.Y）");

    /// <summary>尝试解析 "X.Y" 版本号。非法格式返回 false。</summary>
    public static bool TryParse(string version, out AssetVersion result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(version))
            return false;
        var parts = version.Split('.');
        if (parts.Length != 2)
            return false;
        if (!int.TryParse(parts[0], out var major) || major < 0)
            return false;
        if (!int.TryParse(parts[1], out var minor) || minor < 0)
            return false;
        result = new AssetVersion(major, minor);
        return true;
    }

    public override string ToString() => $"{Major}.{Minor}";

    /// <summary>是否与框架兼容（Major == <see cref="AssetFramework.Version"/>）。</summary>
    public bool IsFrameworkCompatible() => Major == AssetFramework.Version;

    /// <summary>前两段相同（Major+Minor 一致）→ 严格模式下的"保留"判定。</summary>
    public bool SameRelease(AssetVersion other) => Major == other.Major && Minor == other.Minor;

    /// <summary>仅 Major 相同 → 非严格模式下的"合并加载"判定。</summary>
    public bool SameMajor(AssetVersion other) => Major == other.Major;
}

/// <summary>框架引擎兼容版本常量。</summary>
public static class AssetFramework
{
    /// <summary>当前框架兼容版本（Major）。修改框架大版本时递增。</summary>
    public const int Version = 1;
}
