using System.Text.Json;

namespace Orange.Ams.Tools;

/// <summary>
/// 工具元数据（层1 包注册的内容）——包内单个 tool 的元数据。
/// 携带来源类型枚举 + 描述 + schema + 源文件路径 + 加载方法（loader 模式）。
/// 由 ToolPackageRegistry 持有；元数据注册后工具不可用（无执行逻辑），
/// 经 BindExecutable 绑定执行逻辑（ToolFunction）后可用。
/// 动态工具（Script/Assembly）的 schema 不持久化（Q13-b），加载时由反射生成；
/// 仅内置 Reflection 元数据经 From() 携带 schema。
/// </summary>
public sealed class ToolMetadata
{
    /// <summary>所属包名。</summary>
    public string Package { get; }

    /// <summary>工具 ID（包内标识）。</summary>
    public string ToolId { get; }

    /// <summary>工具全局唯一名 = 包名_toolID。</summary>
    public string FullName => $"{Package}_{ToolId}";

    /// <summary>工具描述。</summary>
    public string Description { get; }

    /// <summary>
    /// 完整 OpenAI function schema JSON（与 ToolFunction.FunctionSchema 同构）。
    /// 动态工具（Script/Assembly）为 null——schema 不持久化，加载时由反射逻辑生成（Q13-b）。
    /// </summary>
    public JsonElement? Schema { get; }

    /// <summary>来源类型（loader 分发依据）。</summary>
    public ToolSourceType SourceType { get; }

    /// <summary>相对包目录的源文件路径（.csx / .dll）；内置 Reflection 元数据为 null。</summary>
    public string? Path { get; }

    public ToolMetadata(
        string package,
        string toolId,
        string description,
        JsonElement? schema,
        ToolSourceType sourceType,
        string? path = null)
    {
        if (string.IsNullOrWhiteSpace(package))
            throw new ArgumentException("包名不能为空", nameof(package));
        if (package.Contains('_'))
            throw new ArgumentException($"包名不能包含 '_'（分隔符）：{package}", nameof(package));
        if (string.IsNullOrWhiteSpace(toolId))
            throw new ArgumentException("工具 ID 不能为空", nameof(toolId));
        Package = package;
        ToolId = toolId;
        Description = description ?? throw new ArgumentNullException(nameof(description));
        Schema = schema;
        SourceType = sourceType;
        Path = path;
    }

    /// <summary>从 ToolFunction 提取元数据（内置工具元数据由扫描产物提取；schema 有值）。</summary>
    public static ToolMetadata From(ToolFunction function, ToolSourceType sourceType)
    {
        ArgumentNullException.ThrowIfNull(function);
        return new ToolMetadata(function.Package, function.ToolId, function.Description, function.FunctionSchema, sourceType);
    }

    /// <summary>
    /// 加载执行逻辑（loader 模式）——按 SourceType 从 ToolLoaderRegistry 选择 loader 加载。
    /// 未注册 loader 返回 null；loader 加载失败（编译错误等）抛 <see cref="ToolLoadException"/>。
    /// </summary>
    public ToolFunction? Load()
    {
        var loader = ToolLoaderRegistry.Get(SourceType);
        if (loader is null)
            return null;
        return loader.Load(this);
    }
}
