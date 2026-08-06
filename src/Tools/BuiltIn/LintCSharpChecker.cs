using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// C#/.csx 检查（Roslyn，I-Q1 裁决 b 混合）：
/// .cs 单文件 → 语法级（ParseText）；.cs 多文件 → 编译级（CSharpCompilation + ScriptCompiler.CollectReferences），
/// 引用类错误码（CS0246 等）单独归类标注"可能误报"；.csx → 脚本编译（CreateScriptCompilation）。
/// </summary>
public static class LintCSharpChecker
{
    /// <summary>引用相关错误码——编译级诊断中这些可能源于缺少项目引用而非代码本身。</summary>
    private static readonly HashSet<string> ReferenceRelatedCodes = new(StringComparer.Ordinal)
    {
        "CS0246", // 找不到类型或命名空间
        "CS0234", // 命名空间中不存在类型或命名空间
        "CS1061", // 不包含定义
        "CS0103", // 名称不存在
        "CS0518", // 预定义类型未定义
        "CS1729", // 类型不包含带 X 参数的构造函数
        "CS0308", // 泛型方法/类型使用错误
    };

    /// <summary>单文件语法级检查（error + warning 语法诊断）。</summary>
    public static List<LintDiagnostic> CheckSingleSyntax(string filePath, string code)
    {
        var tree = CSharpSyntaxTree.ParseText(code, path: filePath);
        var diags = new List<LintDiagnostic>();
        foreach (var d in tree.GetDiagnostics())
        {
            if (d.Severity is not (DiagnosticSeverity.Error or DiagnosticSeverity.Warning))
                continue;
            diags.Add(ToDiagnostic(d, filePath));
        }
        return diags;
    }

    /// <summary>多文件编译级检查（error + warning，引用类错误归类标注）。
    /// 返回按文件绝对路径分组的诊断字典（供调用方按文件拆分结果条目）。</summary>
    public static Dictionary<string, List<LintDiagnostic>> CheckCompilation(IReadOnlyList<string> files, IReadOnlyList<string> contents)
    {
        var byFile = files.ToDictionary(f => Path.GetFullPath(f), _ => new List<LintDiagnostic>(), StringComparer.OrdinalIgnoreCase);
        if (files.Count == 0)
            return byFile;

        var trees = new List<SyntaxTree>(files.Count);
        for (var i = 0; i < files.Count; i++)
            trees.Add(CSharpSyntaxTree.ParseText(contents[i], path: Path.GetFullPath(files[i])));

        var compilation = CSharpCompilation.Create(
            "lint_check",
            trees,
            ScriptCompiler.CollectReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug));

        foreach (var d in compilation.GetDiagnostics())
        {
            if (d.Severity is not (DiagnosticSeverity.Error or DiagnosticSeverity.Warning))
                continue;
            if (!d.Location.IsInSource)
                continue; // 跳过无源码位置（程序集级）诊断
            var filePath = d.Location.SourceTree?.FilePath ?? files[0];
            if (!byFile.TryGetValue(filePath, out var list))
                continue;
            var diag = ToDiagnostic(d, filePath);
            if (d.Severity == DiagnosticSeverity.Error && ReferenceRelatedCodes.Contains(d.Id))
                diag = diag.WithSuspectedMissingReference();
            list.Add(diag);
        }
        return byFile;
    }

    /// <summary>.csx 脚本编译检查（脚本编译：顶层语句合法，不报 CS8802 等假错误）。</summary>
    public static List<LintDiagnostic> CheckCsx(string filePath, string code)
    {
        // 脚本 kind：顶层语句（var x = 1;）在 Regular 模式会报 CS8803 假错误
        var parseOptions = CSharpParseOptions.Default.WithKind(SourceCodeKind.Script);
        var tree = CSharpSyntaxTree.ParseText(code, parseOptions, path: filePath);
        var compilation = CSharpCompilation.CreateScriptCompilation(
            "lint_csx",
            tree,
            ScriptCompiler.CollectReferences(),
            // 脚本编译（submission）要求 DynamicallyLinkedLibrary 输出类型
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug));

        var diags = new List<LintDiagnostic>();
        foreach (var d in compilation.GetDiagnostics())
        {
            if (d.Severity is not (DiagnosticSeverity.Error or DiagnosticSeverity.Warning))
                continue;
            if (!d.Location.IsInSource)
                continue;
            diags.Add(ToDiagnostic(d, filePath));
        }
        return diags;
    }

    private static LintDiagnostic ToDiagnostic(Diagnostic d, string filePath)
    {
        var linePos = d.Location.GetLineSpan().StartLinePosition;
        var sev = d.Severity == DiagnosticSeverity.Error ? "error" : "warning";
        return new LintDiagnostic(
            linePos.Line + 1,
            linePos.Character + 1,
            sev,
            d.GetMessage(),
            "csharp." + d.Id.ToLowerInvariant(),
            d.Id);
    }
}
