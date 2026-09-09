namespace Orange.Ams.Assets;

/// <summary>
/// 提示词片段文件（metadata + content，一文件多正式版本，对齐提示词外接化 R2/R6）。
/// 目录扁平，命名采用注册表注册名（RoleId / TypeId / 片段语义名）。
/// </summary>
public sealed class PromptFragmentFile
{
    /// <summary>片段 ID（RoleId / TypeId / 语义名）。</summary>
    public string Id { get; set; } = "";

    /// <summary>片段名称。</summary>
    public string Name { get; set; } = "";

    /// <summary>正式版本链（X.Y.Z，按时间追加，最新在末尾）。</summary>
    public List<FragmentVersion> Versions { get; set; } = new();
}

/// <summary>单片段版本（X.Y.Z：前两段与所属资产包一致，Z 本地优化版本）。</summary>
public sealed class FragmentVersion
{
    /// <summary>版本号 X.Y.Z。</summary>
    public string Version { get; set; } = "1.0.0";

    /// <summary>提示词正文。</summary>
    public string Content { get; set; } = "";

    /// <summary>草稿标记（草稿仅存内存不落盘为正式，本字段保留兼容；落盘文件恒为 false）。</summary>
    public bool IsDraft { get; set; }
}

/// <summary>
/// 片段版本号 X.Y.Z（R6：X1 = 框架兼容版本，须与框架版本一致；X2 = 成套片段集版本；X3 = 本地优化版本，
/// 首次加载分配 1，每次定稿递增）。
/// </summary>
public readonly record struct FragmentVersionNumber(int Major, int Minor, int Patch)
{
    /// <summary>尝试解析 "X.Y.Z"。非法格式返回 false。</summary>
    public static bool TryParse(string version, out FragmentVersionNumber result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(version))
            return false;
        var parts = version.Split('.');
        if (parts.Length != 3)
            return false;
        if (!int.TryParse(parts[0], out var major) || major < 0)
            return false;
        if (!int.TryParse(parts[1], out var minor) || minor < 0)
            return false;
        if (!int.TryParse(parts[2], out var patch) || patch < 0)
            return false;
        result = new FragmentVersionNumber(major, minor, patch);
        return true;
    }

    /// <summary>解析 "X.Y.Z"。非法格式抛 <see cref="FormatException"/>。</summary>
    public static FragmentVersionNumber Parse(string version)
        => TryParse(version, out var result)
            ? result
            : throw new FormatException($"片段版本号格式非法：'{version}'（应为 X.Y.Z）");

    /// <summary>本地优化版本递增（Z+1，定稿时用）。N-6：Patch 达 int.MaxValue 时饱和（不回绕负数）。</summary>
    public FragmentVersionNumber IncrementPatch()
        => Patch == int.MaxValue
            ? new FragmentVersionNumber(Major, Minor, Patch)
            : new FragmentVersionNumber(Major, Minor, Patch + 1);

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}

/// <summary>片段元数据信息（反思状态注入用，R9：ID/当前版本/文件路径/可修改性）。</summary>
public sealed class PromptFragmentInfo
{
    /// <summary>片段 ID。</summary>
    public required string Id { get; init; }

    /// <summary>当前生效版本号（草稿存在时为最新正式版本号；无版本链为空）。</summary>
    public required string Version { get; init; }

    /// <summary>片段文件绝对路径（磁盘版本目录；仅嵌入式兜底时为 null）。</summary>
    public string? FilePath { get; init; }

    /// <summary>可修改性（磁盘片段文件可编辑；嵌入式兜底不可编辑）。</summary>
    public required bool Editable { get; init; }
}
