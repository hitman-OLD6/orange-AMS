namespace Orange.Ams.Assets;

/// <summary>
/// 内置版本提供者——首次启动无版本时，从嵌入资源释放内置版本 1.0 到 .ams/versions/builtin-1.0/。
/// 幂等：目标目录已存在不覆盖（保留用户修改）。资源名从程序集清单枚举（逻辑名含 src 段无妨），
/// 取 "BuiltinVersion." 段之后的相对路径（内置文件名不含 '.'）。
/// </summary>
public static class BuiltinVersionProvider
{
    /// <summary>内置版本 ID（.ams/versions/ 下目录名）。</summary>
    public const string BuiltinVersionId = "builtin-1.0";

    /// <summary>是否已安装内置版本（manifest.json 存在）。</summary>
    public static bool IsInstalled(string workspaceRoot)
        => File.Exists(Path.Combine(workspaceRoot, ".ams", "versions", BuiltinVersionId, "manifest.json"));

    /// <summary>从嵌入资源释放内置版本到 .ams/versions/builtin-1.0/。已就绪则跳过返回 true（视为已就绪）。</summary>
    public static bool Generate(string workspaceRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        try
        {
            var targetRoot = Path.Combine(workspaceRoot, ".ams", "versions", BuiltinVersionId);
            // m-7：以 manifest.json 存在判幂等——半成品目录（无 manifest）视为未就绪，重新生成补齐，
            // 而非错误跳过（Directory.Exists 会把中断/部分释放的目录误判为已就绪）
            if (File.Exists(Path.Combine(targetRoot, "manifest.json")))
                return true;

            var assembly = typeof(BuiltinVersionProvider).Assembly;
            var written = 0;
            foreach (var resourceName in assembly.GetManifestResourceNames())
            {
                if (!TryResolveBuiltinPath(resourceName, out var relativePath))
                    continue;
                using var stream = assembly.GetManifestResourceStream(resourceName);
                if (stream is null)
                    continue;
                // 资源相对路径首段为版本目录（如 "1.0"），targetRoot 已含 builtin-1.0 → 跳过首段
                var targetPath = Path.Combine(targetRoot, TrimLeadingVersionSegment(relativePath));
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                using var output = File.Create(targetPath);
                stream.CopyTo(output);
                written++;
            }
            // 无匹配资源（EmbeddedResource 未配置/缺失）→ 失败
            return written > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>从资源名解析内置版本相对路径（BuiltinVersion. 段之后；内置文件名不含 '.'）。
    /// 兼容 MSBuild 默认资源逻辑名转义：以数字开头的路径段带 '_' 前缀（如目录 "1.0" → 段 "_1._0"），
    /// 解析时还原 '_' 前缀并将连续全数字段合并为单层目录（如 "1","0" → "1.0"）。</summary>
    internal static bool TryResolveBuiltinPath(string resourceName, out string relativePath)
    {
        relativePath = "";
        const string marker = "BuiltinVersion.";
        var idx = resourceName.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0)
            return false;
        var tail = resourceName[(idx + marker.Length)..];
        if (!tail.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return false;
        tail = tail[..^5]; // 去 ".json"
        var segments = tail.Split('.').ToList();
        // 还原 MSBuild 数字段 '_' 前缀（"_1" → "1"）
        for (var i = 0; i < segments.Count; i++)
        {
            if (segments[i].Length > 1 && segments[i][0] == '_' && char.IsDigit(segments[i][1]))
                segments[i] = segments[i][1..];
        }
        // 连续全数字段合并为单层目录（"1","0" → "1.0"）
        var merged = new List<string>();
        foreach (var segment in segments)
        {
            if (merged.Count > 0 && IsAllDigits(merged[^1]) && IsAllDigits(segment))
                merged[^1] += "." + segment;
            else
                merged.Add(segment);
        }
        if (merged.Count < 2)
            return false;
        var dir = Path.Combine(merged.Take(merged.Count - 1).ToArray());
        relativePath = Path.Combine(dir, merged[^1] + ".json");
        return true;
    }

    private static bool IsAllDigits(string s)
        => s.Length > 0 && s.All(char.IsDigit);

    /// <summary>去除资源相对路径的首段（版本目录，如 "1.0"），磁盘 targetRoot 已对应版本 ID 目录。</summary>
    private static string TrimLeadingVersionSegment(string relativePath)
    {
        var parts = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Length > 1 ? Path.Combine(parts[1..]) : relativePath;
    }
}
