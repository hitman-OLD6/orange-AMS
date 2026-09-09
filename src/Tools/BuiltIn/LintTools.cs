using System.Text.Json;
using System.Text.Json.Nodes;

using HtmlAgilityPack;

using Orange.Ams.Serialization;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 静态语法检查工具集（basis 包）——agent 编程后自查代码，提高编程准确率。
/// 工作流：修改代码 → LintCode 自查 → 构建/测试。语言分发：C#/.csx 用 Roslyn；外部语言优先调用
/// 已安装工具链（tsc/node/python/gcc/go/rustc/javac），缺失时降级内置轻量检查（mode=fallback）；
/// HTML 用 HtmlAgilityPack 解析、CSS 内置轻量（mode=builtin）。输出结构化 JSON。
/// </summary>
[ToolPackage("lint")]
public static class LintTools
{
    private const int DefaultTimeoutSeconds = 120;
    private const int MaxLintFiles = 200;
    private const long MaxLintFileSize = 2 * 1024 * 1024; // 2 MB
    private const int MaxLintDirDepth = 20;
    private const int MaxOutputChars = 2000;       // 返回 JSON 字符数上限，超出仅返回统计（不输出诊断正文）
    private const int MaxCodeSummaryEntries = 10;  // 超限统计中按错误码聚合的最大条目数

    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "bin", "obj", "node_modules", ".vs", ".idea", ".vscode",
        "TestResults", "packages", "dist", "build", ".ams", ".codebuddy",
    };

    /// <summary>对代码文件做静态语法检查（单文件/多文件）。</summary>
    [ToolFunction("对代码文件做静态语法检查。支持 C#(.cs)、.csx 脚本、TypeScript/JavaScript、Python、C/C++、Go、Rust、Java、HTML、CSS。优先调用已安装工具链（tsc/node/python/gcc/g++/go/rustc/javac）做真实语法检查；工具链缺失时降级为内置轻量检查（括号/引号/注释配对+截断检测）并在结果 mode 字段标注。输出结构化 JSON：summary（errorCount/warningCount/fallbackCount 等）+ results[]（file/mode/language/diagnostics[]，每条含 line/column/severity/message/rule/code）。建议在修改代码后、执行构建前调用本工具自查。", TimeoutSeconds = 120)]
    public static async Task<object> LintCode(
        [ToolParameter("要检查的文件路径列表（相对工作区或绝对路径，必须在工作区内）。支持 .cs/.csx/.ts/.tsx/.js/.py/.c/.cpp/.go/.rs/.java/.html/.css 等")] List<string> paths,
        [ToolParameter("强制指定语言（可选）。合法值: csharp/csx/typescript/javascript/python/c/cpp/go/rust/java/html/css。默认按扩展名自动识别")] string? language = null,
        ToolCallContext context = null!,
        CancellationToken ct = default)
    {
        try
        {
            if (paths is null || paths.Count == 0)
                return ToolResult.Error(context.ToolCallId, "paths 不能为空");
            if (paths.Count > MaxLintFiles)
                return ToolResult.Error(context.ToolCallId, $"paths 数量超过上限 {MaxLintFiles}");

            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            LintLanguage? forced = null;
            if (!string.IsNullOrWhiteSpace(language))
            {
                if (!LintLanguageDetector.TryParse(language, out var lang))
                    return ToolResult.Error(context.ToolCallId, $"不支持的语言 '{language}'。合法值: {LintLanguageDetector.ValidNames}");
                forced = lang;
            }

            // 解析 + 校验路径
            var resolved = new List<(string FullPath, LintLanguage Lang, string Display)>();
            foreach (var p in paths)
            {
                var full = ResolvePath(workspaceRoot, p);
                if (!IsInsideWorkspace(workspaceRoot, full))
                    return ToolResult.Error(context.ToolCallId,
                        $"安全限制: 路径必须在工作区内。请求路径 '{p}' 解析为 '{full}'，超出 '{workspaceRoot}'");
                if (!File.Exists(full))
                    continue; // 不存在跳过（统计在 summary）
                if (new FileInfo(full).Length > MaxLintFileSize)
                    continue;

                var lang = forced ?? LintLanguageDetector.Detect(full);
                if (lang is null)
                    continue;
                resolved.Add((full, lang.Value, ToDisplayPath(workspaceRoot, full)));
            }

            var results = await CheckResolvedAsync(workspaceRoot, resolved, ct);
            return BuildResult(results, paths.Count, context.ToolCallId);
        }
        catch (OperationCanceledException)
        {
            return ToolResult.Timeout(context.ToolCallId, "检查超时或被取消");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"检查失败: {ex.Message}");
        }
    }

    /// <summary>递归检查目录下的代码文件。</summary>
    [ToolFunction("递归检查目录下的代码文件。按扩展名过滤（默认全部支持的语言扩展名），忽略 bin/obj/node_modules/.git 等噪声目录。输出与 LintCode 相同的结构化 JSON。", TimeoutSeconds = 120)]
    public static async Task<object> LintDirectory(
        [ToolParameter("目录路径（相对工作区或绝对路径，必须在工作区内）")] string dir,
        [ToolParameter("是否递归子目录，默认 true")] bool? recursive = null,
        [ToolParameter("限定检查的扩展名列表（不含点，如 [\"cs\",\"py\"]）。默认全部支持的语言")] List<string>? extensions = null,
        ToolCallContext context = null!,
        CancellationToken ct = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(dir))
                return ToolResult.Error(context.ToolCallId, "dir 不能为空");

            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var fullDir = ResolvePath(workspaceRoot, dir);
            if (!IsInsideWorkspace(workspaceRoot, fullDir))
                return ToolResult.Error(context.ToolCallId,
                    $"安全限制: 目录必须在工作区内。请求路径 '{dir}' 解析为 '{fullDir}'，超出 '{workspaceRoot}'");
            if (!Directory.Exists(fullDir))
                return ToolResult.Error(context.ToolCallId, $"目录不存在: {dir}");

            // 扩展名过滤集合
            var extSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (extensions is not null && extensions.Count > 0)
            {
                foreach (var e in extensions)
                    extSet.Add("." + e.TrimStart('.'));
            }
            else
            {
                foreach (var e in LintLanguageDetector.AllExtensions)
                    extSet.Add(e);
            }

            var recurse = recursive ?? true;
            var files = EnumerateFilesSafe(fullDir, recurse ? MaxLintDirDepth : 0, extSet, ct).Take(MaxLintFiles).ToList();

            var resolved = new List<(string FullPath, LintLanguage Lang, string Display)>();
            foreach (var f in files)
            {
                var lang = LintLanguageDetector.Detect(f);
                if (lang is null)
                    continue;
                if (new FileInfo(f).Length > MaxLintFileSize)
                    continue;
                resolved.Add((f, lang.Value, ToDisplayPath(workspaceRoot, f)));
            }

            var results = await CheckResolvedAsync(workspaceRoot, resolved, ct);
            return BuildResult(results, files.Count, context.ToolCallId);
        }
        catch (OperationCanceledException)
        {
            return ToolResult.Timeout(context.ToolCallId, "目录检查超时或被取消");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"目录检查失败: {ex.Message}");
        }
    }

    // ── 检查编排 ──────────────────────────────────────────────

    /// <summary>按语言分组检查：C# 多文件编译级；其余逐个检查。</summary>
    private static async Task<List<LintFileResult>> CheckResolvedAsync(
        string workspaceRoot,
        List<(string FullPath, LintLanguage Lang, string Display)> resolved,
        CancellationToken ct)
    {
        var results = new List<LintFileResult>();

        // C# 多文件 → 编译级（一次编译全部，诊断按文件拆分到各自条目）
        var csGroup = resolved.Where(r => r.Lang == LintLanguage.CSharp).ToList();
        if (csGroup.Count > 1)
        {
            var files = csGroup.Select(r => r.FullPath).ToList();
            var contents = files.Select(ReadFileSafe).ToList();
            var byFile = LintCSharpChecker.CheckCompilation(files, contents);
            foreach (var r in csGroup)
            {
                var diags = byFile.TryGetValue(r.FullPath, out var d) ? d : new List<LintDiagnostic>();
                results.Add(new LintFileResult(r.Display, LintMode.Full, "csharp", diags));
            }
        }

        foreach (var item in resolved)
        {
            if (ct.IsCancellationRequested)
                return results;
            if (item.Lang == LintLanguage.CSharp && csGroup.Count > 1)
                continue; // 已由编译级覆盖
            var r = await CheckFileAsync(workspaceRoot, item.FullPath, item.Lang, item.Display, ct);
            results.Add(r);
        }
        return results;
    }

    private static async Task<LintFileResult> CheckFileAsync(
        string workspaceRoot, string fullPath, LintLanguage lang, string display, CancellationToken ct)
    {
        var code = ReadFileSafe(fullPath);
        switch (lang)
        {
            case LintLanguage.CSharp:
                return new LintFileResult(display, LintMode.Full, "csharp", LintCSharpChecker.CheckSingleSyntax(fullPath, code));
            case LintLanguage.Csx:
                return new LintFileResult(display, LintMode.Full, "csx", LintCSharpChecker.CheckCsx(fullPath, code));
            case LintLanguage.Html:
                return new LintFileResult(display, LintMode.Builtin, "html", CheckHtml(code));
            case LintLanguage.Css:
                return new LintFileResult(display, LintMode.Builtin, "css", LintFallbackChecker.Check(code, lang));
            default:
                return await CheckCliAsync(workspaceRoot, fullPath, lang, display, ct);
        }
    }

    /// <summary>外部语言 CLI 检查；CLI 不可用 → 降级内置轻量（mode=fallback）。</summary>
    private static async Task<LintFileResult> CheckCliAsync(
        string workspaceRoot, string fullPath, LintLanguage lang, string display, CancellationToken ct)
    {
        var cmd = LintCliParser.BuildCommand(lang, fullPath);
        var languageName = lang.ToString().ToLowerInvariant();
        if (cmd is null)
        {
            var fb = LintFallbackChecker.Check(ReadFileSafe(fullPath), lang);
            return new LintFileResult(display, LintMode.Fallback, languageName, fb);
        }

        // 命令候选回退（python→python3、gcc→clang）
        string? executable = null;
        foreach (var candidate in LintCliParser.ExecutableCandidates(cmd.Value.executable))
        {
            executable = LintCliRunner.FindExecutable(candidate, workspaceRoot);
            if (executable is not null)
                break;
        }
        if (executable is null)
        {
            var fb = LintFallbackChecker.Check(ReadFileSafe(fullPath), lang);
            return new LintFileResult(display, LintMode.Fallback, languageName, fb);
        }

        var (exitCode, stdout, stderr, timedOut) = await LintCliRunner.RunAsync(
            executable, cmd.Value.arguments, workspaceRoot, TimeSpan.FromSeconds(DefaultTimeoutSeconds), ct);

        var output = string.Join("\n", stdout, stderr);

        // Go 特殊：单文件 go vet 包上下文失败 → 降级 gofmt -e（纯语法检查）
        if (lang == LintLanguage.Go && exitCode != 0 && LintCliParser.IsGoVetContextError(output))
        {
            var gofmt = LintCliRunner.FindExecutable("gofmt", workspaceRoot);
            if (gofmt is not null)
            {
                (exitCode, stdout, stderr, timedOut) = await LintCliRunner.RunAsync(
                    gofmt, $"-e {Quote(fullPath)}", workspaceRoot, TimeSpan.FromSeconds(DefaultTimeoutSeconds), ct);
                output = string.Join("\n", stdout, stderr);
            }
            else
            {
                var fb = LintFallbackChecker.Check(ReadFileSafe(fullPath), lang);
                return new LintFileResult(display, LintMode.Fallback, languageName, fb);
            }
        }

        var diags = exitCode == 0
            ? new List<LintDiagnostic>()
            : LintCliParser.ParseOutput(lang, output);
        return new LintFileResult(display, LintMode.Full, languageName, diags, timedOut);
    }

    /// <summary>HTML 检查（HtmlAgilityPack 解析错误）。</summary>
    private static List<LintDiagnostic> CheckHtml(string code)
    {
        var diags = new List<LintDiagnostic>();
        var doc = new HtmlDocument();
        doc.LoadHtml(code);
        if (doc.ParseErrors is not null)
        {
            foreach (var err in doc.ParseErrors)
            {
                diags.Add(new LintDiagnostic(err.Line, 1, "error", $"{err.Reason}（code: {err.Code}）", "html.parse-error"));
            }
        }
        return diags;
    }

    // ── 输出构建 ──────────────────────────────────────────────

    private static object BuildResult(
        List<LintFileResult> results,
        int totalRequested,
        string toolCallId)
    {
        var errorCount = 0;
        var warningCount = 0;
        var fallbackCount = 0;
        var timedOutCount = 0;
        foreach (var r in results)
        {
            errorCount += r.Diagnostics.Count(d => d.Severity == "error");
            warningCount += r.Diagnostics.Count(d => d.Severity == "warning");
            if (r.Mode == LintMode.Fallback)
                fallbackCount++;
            if (r.TimedOut)
                timedOutCount++;
        }

        // 键名剥离（对齐 SearchFile）：results[] 与各 diagnostics[] 均剥离；code=null 归一 ""（保证结构一致分组）
        var node = JsonSerializer.SerializeToNode(new
        {
            summary = new
            {
                totalRequested,
                checkedFiles = results.Count,
                skippedFiles = Math.Max(0, totalRequested - results.Count),
                errorCount,
                warningCount,
                fallbackCount,
                timedOutCount,
            },
            results = results.Select(ToOutputObject).ToList(),
        });
        if (node is JsonObject obj && obj["results"] is JsonArray resultsArray)
        {
            KeyStripper.Strip(resultsArray);
            foreach (var r in resultsArray)
            {
                if (r is JsonObject ro && ro["diagnostics"] is JsonArray da)
                    KeyStripper.Strip(da);
            }
        }

        var json = node!.ToJsonString();
        if (json.Length > MaxOutputChars)
        {
            // 范围过大：仅返回统计（涉及文件数 + 错误码分布），不输出诊断正文
            var totalDiagnostics = results.Sum(r => r.Diagnostics.Count);
            var affectedFiles = results.Count(r => r.Diagnostics.Count > 0);
            var codeDist = results
                .SelectMany(r => r.Diagnostics)
                .GroupBy(d => string.IsNullOrEmpty(d.Code) ? "(无)" : d.Code)
                .OrderByDescending(g => g.Count())
                .Take(MaxCodeSummaryEntries)
                .Select(g => $"{g.Key}×{g.Count()}");
            return ToolResult.Error(toolCallId,
                $"检查结果过大：{results.Count} 个文件 / {totalDiagnostics} 条诊断 / {errorCount} 错误 / {warningCount} 警告，" +
                $"序列化后 {json.Length} 字符超过 {MaxOutputChars} 字符上限，建议缩小检查范围后重试。涉及文件数：{affectedFiles}。" +
                $"按错误码分布：{string.Join(", ", codeDist)}");
        }
        return node;
    }

    private static object ToOutputObject(LintFileResult r) => new
    {
        file = r.File,
        mode = r.Mode.ToString().ToLowerInvariant(),
        language = r.Language,
        timedOut = r.TimedOut,
        diagnostics = r.Diagnostics.Select(d => new
        {
            line = d.Line,
            column = d.Column,
            severity = d.Severity,
            message = d.Message,
            rule = d.Rule,
            code = d.Code ?? "",
        }).ToList(),
    };

    // ── 辅助方法 ──────────────────────────────────────────────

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

    private static string ResolvePath(string workspaceRoot, string path)
        => Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(workspaceRoot, path));

    private static bool IsInsideWorkspace(string workspaceRoot, string resolvedPath)
    {
        var normalized = Path.GetFullPath(resolvedPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetFullPath(workspaceRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return normalized.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, root, StringComparison.OrdinalIgnoreCase);
    }

    private static string ToDisplayPath(string workspaceRoot, string fullPath)
        => Path.GetRelativePath(workspaceRoot, fullPath).Replace('\\', '/');

    private static string Quote(string path)
        => path.Contains(' ') ? $"\"{path}\"" : path;

    /// <summary>安全递归枚举文件（栈式 DFS + 深度限制 + 忽略噪声目录 + 扩展名过滤）。</summary>
    private static IEnumerable<string> EnumerateFilesSafe(string root, int maxDepth, HashSet<string> extSet, CancellationToken ct)
    {
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 0));

        while (stack.Count > 0)
        {
            if (ct.IsCancellationRequested)
                yield break;

            var (dir, depth) = stack.Pop();
            string[]? files = null;
            try { files = Directory.GetFiles(dir); }
            catch { continue; }

            foreach (var file in files)
            {
                if (extSet.Contains(Path.GetExtension(file)))
                    yield return file;
            }

            if (maxDepth <= 0 || depth >= maxDepth)
                continue;
            string[]? subDirs = null;
            try { subDirs = Directory.GetDirectories(dir); }
            catch { continue; }
            foreach (var sub in subDirs)
            {
                var name = Path.GetFileName(sub);
                if (IgnoredDirs.Contains(name))
                    continue;
                stack.Push((sub, depth + 1));
            }
        }
    }
}
