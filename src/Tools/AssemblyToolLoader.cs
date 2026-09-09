using System.Runtime.Loader;

namespace Orange.Ams.Tools;

/// <summary>
/// Assembly loader（.dll）——读 .dll 字节 → collectible ALC 加载 → 按元数据定位单个 tool（Q13-a：元数据为准）。
/// 一个 .dll 程序集内可有多个 [ToolFunction]，loader 按 toolId 匹配提取元数据对应的单个方法（须唯一）。
/// </summary>
public sealed class AssemblyToolLoader : IToolLoader
{
    public ToolFunction? Load(ToolMetadata metadata, PackageLoadSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (metadata.SourceType != ToolSourceType.Assembly)
            throw new ToolLoadException($"元数据 '{metadata.FullName}' 来源类型为 {metadata.SourceType}，非 Assembly");
        if (string.IsNullOrWhiteSpace(metadata.Path))
            throw new ToolLoadException($"工具 '{metadata.FullName}' 元数据缺少源文件路径（path）");

        byte[] bytes;
        try
        {
            var dllPath = ToolPackageStore.ResolveSourcePath(metadata.Package, metadata.Path);
            bytes = File.ReadAllBytes(dllPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ToolLoadException($"工具 '{metadata.FullName}' 读取程序集失败（{metadata.Path}）：{ex.Message}", ex);
        }

        var alc = session?.Alc ?? new AssemblyLoadContext($"ams-assembly-{metadata.FullName}", isCollectible: true);
        using var ms = new MemoryStream(bytes);
        var assembly = alc.LoadFromStream(ms);

        return ToolReflectionHelper.CreateToolFromAssembly(assembly, metadata);
    }
}
