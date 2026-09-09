using System.Text.Json.Nodes;

namespace Orange.Ams.AiService;

/// <summary>
/// AI 服务目录扫描工具——递归枚举 `{amsRoot}/ai-services/` 下全部 `*.json`，
/// 跳过（并单独归入 Disabled）任何层级名为 `disable` 的目录。
/// 由 <see cref="AiServiceManager"/> 加载/重载与 UI 配置面板共用，
/// 保证「递归 + disable 排除」规则唯一（grill/config-reload-and-edit Q1）。
/// </summary>
public static class AiServiceDirectoryScanner
{
    /// <summary>扫描例外区目录名（大小写不敏感）。</summary>
    public const string DisableDirName = "disable";

    /// <summary>
    /// 枚举服务文件：Available = 非 disable 目录下的 json；Disabled = 任意层级 disable 目录下的 json。
    /// `ai-services` 目录不存在时两者皆空。结果按相对路径稳定排序。
    /// </summary>
    public static AiServiceFileScanResult EnumerateServiceFiles(string amsRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(amsRoot);

        var root = Path.Combine(Path.GetFullPath(amsRoot), "ai-services");
        var available = new List<AiServiceConfigFile>();
        var disabled = new List<AiServiceConfigFile>();

        if (!Directory.Exists(root))
            return new AiServiceFileScanResult(available, disabled);

        foreach (var file in Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file);
            var dir = Path.GetDirectoryName(relative) ?? "";
            var isDisabled = dir.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(seg => string.Equals(seg, DisableDirName, StringComparison.OrdinalIgnoreCase));

            var item = new AiServiceConfigFile(Path.GetFullPath(file), dir, Path.GetFileName(file));
            (isDisabled ? disabled : available).Add(item);
        }

        available.Sort(static (a, b) => string.CompareOrdinal(a.RelativePath, b.RelativePath));
        disabled.Sort(static (a, b) => string.CompareOrdinal(a.RelativePath, b.RelativePath));
        return new AiServiceFileScanResult(available, disabled);
    }

    /// <summary>解析服务文件头部字段（serviceId/provider），供 UI 列表摘要展示。解析失败返回 null。</summary>
    public static (string ServiceId, string Provider)? TryReadHeader(string filePath)
    {
        if (!File.Exists(filePath))
            return null;

        try
        {
            var json = File.ReadAllText(filePath);
            if (string.IsNullOrWhiteSpace(json))
                return null;

            var node = JsonNode.Parse(json) as JsonObject;
            if (node is null)
                return null;

            var serviceId = node["serviceId"]?.GetValue<string>();
            var provider = node["provider"]?.GetValue<string>();
            return (serviceId ?? "", provider ?? "");
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>服务文件扫描结果：可用区 + 禁用区。</summary>
public sealed record AiServiceFileScanResult(
    IReadOnlyList<AiServiceConfigFile> Available,
    IReadOnlyList<AiServiceConfigFile> Disabled);

/// <summary>单个服务配置 json 文件描述。</summary>
/// <param name="FilePath">绝对路径。</param>
/// <param name="RelativeDirectory">相对 `ai-services` 根目录的目录（不含文件名）；顶层文件为空串。</param>
/// <param name="FileName">文件名（含 .json 扩展名）。</param>
public sealed record AiServiceConfigFile(string FilePath, string RelativeDirectory, string FileName)
{
    /// <summary>相对 `ai-services` 根的完整路径（目录 + 文件名），供排序与展示。</summary>
    public string RelativePath => string.IsNullOrEmpty(RelativeDirectory)
        ? FileName
        : Path.Combine(RelativeDirectory, FileName);
}
