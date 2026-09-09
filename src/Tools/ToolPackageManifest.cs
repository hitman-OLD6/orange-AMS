using System.Text.Json.Serialization;

namespace Orange.Ams.Tools;

/// <summary>
/// 工具包清单（磁盘 package.json 的序列化模型，Q14 定稿）——
/// 包元数据（PackageId/Tags）+ tool 元数据列表（每个 tool 一条：toolId/描述/来源类型/源文件路径）。
/// schema 不持久化（Q13-b：加载时由反射逻辑生成）。
/// </summary>
public sealed class ToolPackageManifest
{
    /// <summary>包名（禁止包含 '_'，全名 = 包名_toolID 切分无歧义）。</summary>
    public string PackageId { get; set; } = "";

    /// <summary>包级标签（须在 FrameworkTagRegistry 限定表内，未注册拒绝注册包）。</summary>
    public List<string> Tags { get; set; } = new();

    /// <summary>包内 tool 元数据列表。</summary>
    public List<ToolManifestEntry> Tools { get; set; } = new();
}

/// <summary>
/// 磁盘 manifest 中的单个 tool 条目（Q14 定稿：一个 tool = 一个元数据，含 path/ID 等）。
/// </summary>
public sealed class ToolManifestEntry
{
    /// <summary>工具 ID（包内标识，须与脚本端 [ToolFunction] 携带的 ID 一致，I1-c）。</summary>
    public string ToolId { get; set; } = "";

    /// <summary>工具描述（CreateTool 时从源码 [ToolFunction] 特性提取写入）。</summary>
    public string Description { get; set; } = "";

    /// <summary>来源类型：Script(.csx) / Assembly(.dll)。</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ToolSourceType SourceType { get; set; } = ToolSourceType.Script;

    /// <summary>相对包目录的源文件路径（如 "greet.csx"；.dll 场景多 tool 条目可指向同一 .dll）。</summary>
    public string Path { get; set; } = "";

    /// <summary>转为运行时 ToolMetadata（schema 为 null，加载时由反射生成）。</summary>
    public ToolMetadata ToMetadata(string packageId)
    {
        return new ToolMetadata(packageId, ToolId, Description, schema: null, SourceType, Path);
    }
}
