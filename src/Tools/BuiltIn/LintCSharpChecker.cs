using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// C#/.csx 检查（Roslyn，I-Q1 裁决 b 混合）：
/// .cs 单文件 → 语法级（ParseText）；.cs 多文件 → 编译级（按 csproj 分组、补全项目源码、csproj 感知引用集、
/// 注入 global using + Nullable，消除跨命名空间/引用误报）；.csx → 脚本编译（CreateScriptCompilation）。
/// 引用类错误码（CS0246 等）单独归类标注"可能误报"。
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

    /// <summary>无 csproj 组的默认项目元数据（R1 回退档：ImplicitUsings + Nullable 均启用）。</summary>
    private static readonly LintProjectInfo s_noProject = new(
        "", "net10.0", "", true, true,
        Array.Empty<LintPackageReference>(), Array.Empty<string>(), Array.Empty<string>());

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

    /// <summary>
    /// 多文件编译级检查（error + warning，引用类错误归类标注）。
    /// 修复跨命名空间/引用误报：按 csproj 分组独立编译、补全项目源码、csproj 感知引用集、注入 global using + Nullable。
    /// 返回按文件绝对路径分组的诊断字典（仅含请求检查的文件，补全文件只参与编译不输出）。
    /// </summary>
    public static Dictionary<string, List<LintDiagnostic>> CheckCompilation(IReadOnlyList<string> files, IReadOnlyList<string> contents)
    {
        var byFile = files.ToDictionary(f => Path.GetFullPath(f), _ => new List<LintDiagnostic>(), StringComparer.OrdinalIgnoreCase);
        if (files.Count == 0)
            return byFile;

        // 请求文件绝对路径 → 内容
        var requested = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < files.Count; i++)
            requested[Path.GetFullPath(files[i])] = contents[i];

        foreach (var group in GroupByProject(requested))
        {
            var compilation = CSharpCompilation.Create("lint_check", group.Trees, group.References, group.Options);
            foreach (var d in compilation.GetDiagnostics())
            {
                if (d.Severity is not (DiagnosticSeverity.Error or DiagnosticSeverity.Warning))
                    continue;
                if (!d.Location.IsInSource)
                    continue; // 跳过无源码位置（程序集级）诊断
                var filePath = d.Location.SourceTree?.FilePath ?? "";
                if (!byFile.TryGetValue(filePath, out var list))
                    continue; // 只输出请求检查的文件（补全文件诊断过滤）
                var diag = ToDiagnostic(d, filePath);
                if (d.Severity == DiagnosticSeverity.Error && ReferenceRelatedCodes.Contains(d.Id))
                    diag = diag.WithSuspectedMissingReference();
                list.Add(diag);
            }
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

    // ── 分组编译 ──────────────────────────────────────────────

    /// <summary>编译组：语法树（含 global using 注入）+ 引用集 + 编译选项。</summary>
    private sealed record CompilationGroup(
        List<SyntaxTree> Trees,
        List<MetadataReference> References,
        CSharpCompilationOptions Options);

    /// <summary>按 csproj 分组：同一项目的文件一组，无 csproj 的文件归"无项目"组。</summary>
    private static List<CompilationGroup> GroupByProject(Dictionary<string, string> requested)
    {
        var groups = new List<CompilationGroup>();
        var byProject = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var noProject = new List<string>();

        foreach (var f in requested.Keys)
        {
            var proj = LintProjectContext.FindProjectFile(f);
            if (proj is null)
            {
                noProject.Add(f);
            }
            else
            {
                if (!byProject.TryGetValue(proj, out var list))
                    byProject[proj] = list = new List<string>();
                list.Add(f);
            }
        }

        if (noProject.Count > 0)
            groups.Add(BuildGroup(null, noProject, requested));

        foreach (var (proj, files) in byProject)
            groups.Add(BuildGroup(proj, files, requested));

        return groups;
    }

    private static CompilationGroup BuildGroup(string? csprojPath, List<string> requestedFiles, Dictionary<string, string> requested)
    {
        // 无项目：R1 回退档（默认 global using + Nullable + 宿主引用集）。
        // 编译单元 = 请求文件 + 各请求文件所在目录及子目录全部 .cs（排除归属 csproj 的文件），消除同目录类型误报（I-Q2）。
        if (csprojPath is null)
        {
            var noProjFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in requestedFiles)
                noProjFiles.Add(f);
            foreach (var f in requestedFiles)
                foreach (var candidate in LintProjectContext.EnumerateDirectorySources(f))
                    noProjFiles.Add(candidate);

            var trees = new List<SyntaxTree>(noProjFiles.Count);
            foreach (var f in noProjFiles)
                trees.Add(CSharpSyntaxTree.ParseText(requested.TryGetValue(f, out var c) ? c : ReadFileSafe(f), path: f));
            var globalTree = LintProjectContext.BuildGlobalUsingTree(s_noProject);
            if (globalTree is not null)
                trees.Insert(0, globalTree);
            var refs = ScriptCompiler.CollectReferences();
            var opts = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug)
                .WithNullableContextOptions(NullableContextOptions.Enable);
            return new CompilationGroup(trees, refs, opts);
        }

        var project = LintProjectContext.ParseProject(csprojPath);

        // 引用集构建同时收集 dll 缺失的 ProjectReference 目标项目（未构建）→ 其源码补全到编译单元（I-Q1）
        var missingProjectSources = new List<string>();
        var projRefs = LintProjectContext.BuildReferences(project, missingProjectSources);

        // 编译单元 = 本项目全部源码（补全）+ 请求文件 + dll 缺失的 ProjectReference 目标项目源码
        var compileFiles = LintProjectContext.EnumerateSources(csprojPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in requestedFiles)
            compileFiles.Add(f);
        foreach (var m in missingProjectSources)
        {
            if (Path.GetFullPath(m).Equals(Path.GetFullPath(csprojPath), StringComparison.OrdinalIgnoreCase))
                continue; // 防自身循环引用
            foreach (var f in LintProjectContext.EnumerateSources(m))
                compileFiles.Add(f);
        }

        var projTrees = new List<SyntaxTree>(compileFiles.Count);
        foreach (var f in compileFiles)
            projTrees.Add(CSharpSyntaxTree.ParseText(requested.TryGetValue(f, out var c) ? c : ReadFileSafe(f), path: f));

        var projGlobalTree = LintProjectContext.BuildGlobalUsingTree(project);
        if (projGlobalTree is not null)
            projTrees.Insert(0, projGlobalTree);

        var projOpts = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug)
            .WithNullableContextOptions(project.NullableEnable ? NullableContextOptions.Enable : NullableContextOptions.Disable);

        return new CompilationGroup(projTrees, projRefs, projOpts);
    }

    private static string ReadFileSafe(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch
        {
            return "";
        }
    }

    // ── 诊断转换 ──────────────────────────────────────────────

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
