using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Orange.Ams.Tools;

/// <summary>
/// .csx 脚本编译核心（Roslyn）——把 agent 提供的单文件 C# 源码编译为程序集字节。
/// 一个 .csx = 一个 tool（Q19-c）：编译产物中 [ToolFunction] 方法须恰一个且 toolId 与元数据一致。
/// 引用集采用多级策略（I3-a 定稿）：
///   ① 已加载程序集且 Location 非空 → CreateFromFile；
///   ② Location 空 → 尝试 TRUSTED_PLATFORM_ASSEMBLIES 中仍为物理路径的项；
///   ③ 无法解析的跳过（编译缺引用错误透传 agent，走自检循环）。
/// 该策略与发布形态解耦（单文件默认 / ExcludeFromSingleFile / 多文件均兼容）。
/// </summary>
public static class ScriptCompiler
{
    /// <summary>编译单文件源码。成功返回字节数组 + 空错误列表；失败返回 null + 错误列表。</summary>
    public static byte[]? CompileToBytes(string sourceCode, IEnumerable<MetadataReference> references, out IReadOnlyList<Diagnostic> errors)
    {
        ArgumentNullException.ThrowIfNull(sourceCode);
        var tree = CSharpSyntaxTree.ParseText(sourceCode);
        var compilation = CSharpCompilation.Create(
            "ams_tool",
            new[] { tree },
            references ?? throw new ArgumentNullException(nameof(references)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));

        using var ms = new MemoryStream();
        var emit = compilation.Emit(ms);
        if (!emit.Success)
        {
            errors = emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            return null;
        }
        errors = Array.Empty<Diagnostic>();
        return ms.ToArray();
    }

    /// <summary>编译校验（只取错误，不产出字节）。</summary>
    public static IReadOnlyList<Diagnostic> GetDiagnostics(string sourceCode, IEnumerable<MetadataReference> references)
    {
        ArgumentNullException.ThrowIfNull(sourceCode);
        var tree = CSharpSyntaxTree.ParseText(sourceCode);
        var compilation = CSharpCompilation.Create(
            "ams_tool_check",
            new[] { tree },
            references ?? throw new ArgumentNullException(nameof(references)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
        return compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
    }

    /// <summary>
    /// 收集编译引用集（多级策略，见类注释）。宿主进程已加载的即工具可用的，天然与发布形态一致。
    /// </summary>
    public static List<MetadataReference> CollectReferences()
    {
        var references = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // ① 已加载程序集且 Location 有效（非单文件 / ExcludeFromSingleFile / 共享框架 BCL）
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            var location = assembly.Location;
            if (string.IsNullOrEmpty(location) || !File.Exists(location))
                continue;
            if (seen.Add(location))
                references.Add(MetadataReference.CreateFromFile(location));
        }

        // ② TPA 兜底（framework-dependent 下共享框架 BCL 仍为物理路径）
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (var path in tpa.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    continue;
                if (seen.Add(path))
                    references.Add(MetadataReference.CreateFromFile(path));
            }
        }

        return references;
    }

    /// <summary>把 Roslyn 诊断格式化为一行的可读错误（供 ToolLoadException / 透传 agent）。</summary>
    public static string FormatDiagnostics(IEnumerable<Diagnostic> diagnostics)
    {
        var lines = diagnostics
            .Select(d => $"{d.Location.GetLineSpan().StartLinePosition.Line + 1}: {d.GetMessage()}")
            .ToList();
        return lines.Count == 0 ? "编译失败" : string.Join(Environment.NewLine, lines);
    }
}
