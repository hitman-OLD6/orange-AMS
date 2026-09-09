using System.Runtime.Loader;

namespace Orange.Ams.Tools;

/// <summary>
/// Script loader（.csx）——读源文件 → Roslyn 编译 → collectible ALC 加载 → 反射扫描定位 toolId → ToolFunction。
/// 一个 .csx = 一个 tool（Q19-c）；编译错误 / toolId 不一致抛 <see cref="ToolLoadException"/>（错误透传 agent）。
/// </summary>
public sealed class ScriptToolLoader : IToolLoader
{
    public ToolFunction? Load(ToolMetadata metadata, PackageLoadSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (metadata.SourceType != ToolSourceType.Script)
            throw new ToolLoadException($"元数据 '{metadata.FullName}' 来源类型为 {metadata.SourceType}，非 Script");
        if (string.IsNullOrWhiteSpace(metadata.Path))
            throw new ToolLoadException($"工具 '{metadata.FullName}' 元数据缺少源文件路径（path）");

        // 定位源码文件（相对包目录，防目录穿越）
        string sourcePath;
        string sourceCode;
        try
        {
            sourcePath = ToolPackageStore.ResolveSourcePath(metadata.Package, metadata.Path);
            sourceCode = File.ReadAllText(sourcePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ToolLoadException($"工具 '{metadata.FullName}' 读取脚本失败（{metadata.Path}）：{ex.Message}", ex);
        }

        // 编译（I3-c 定稿：每次重编译，不缓存）
        var bytes = ScriptCompiler.CompileToBytes(sourceCode, ScriptCompiler.CollectReferences(), out var errors);
        if (bytes is null)
            throw new ToolLoadException($"工具 '{metadata.FullName}' 编译失败：{ScriptCompiler.FormatDiagnostics(errors)}");

        // 加载到会话 ALC（或独立 collectible ALC）
        var alc = session?.Alc ?? new AssemblyLoadContext($"ams-script-{metadata.FullName}", isCollectible: true);
        using var ms = new MemoryStream(bytes);
        var assembly = alc.LoadFromStream(ms);

        // 反射定位 toolId + 构建 ToolFunction（元数据为准，I1-c 一致性校验在匹配中体现）
        return ToolReflectionHelper.CreateToolFromAssembly(assembly, metadata);
    }
}
