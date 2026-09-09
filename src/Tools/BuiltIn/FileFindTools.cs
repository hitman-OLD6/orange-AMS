using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Orange.Ams.Serialization;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 文件搜索工具集（file-find 包，2026-08-09 工具包拆分）。
/// 按文件名搜索与全文内容搜索。不持有状态，所有运行时信息从 ToolCallContext 获取。
/// </summary>
[ToolPackage("file-find")]
public static class FileFindTools
{
    [ToolFunction("按文件名模式搜索文件。默认递归并忽略噪声目录。path 必须为 Workspace 内的子目录路径（如 src/ 或 docs/），禁止使用 / 或 C:\\ 等驱动器根路径。搜索有文件数量（2000）和时间（30s）上限，超出则截断返回。useRegex=true 时 pattern 作为正则表达式匹配文件名。")]
    public static object SearchFiles(
        [ToolParameter("文件名通配符（如 *.cs）或正则表达式（useRegex=true 时）")] string pattern,
        [ToolParameter("搜索起始目录，必须是 Workspace 内的相对子目录（如 src/、docs/），禁止使用 / 或 . 等宽泛路径")] string path = ".",
        [ToolParameter("是否包含噪声目录")] bool includeIgnored = false,
        [ToolParameter("是否将 pattern 作为正则表达式匹配文件名")] bool useRegex = false,
        ToolCallContext context = null!,
        CancellationToken ct = default)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolved = ToolHelpers.ResolvePath(workspaceRoot, path);
            if (!Directory.Exists(resolved))
                return ToolResult.Error(context.ToolCallId, $"目录不存在: {path}");

            if (!ToolHelpers.IsInsideWorkspace(workspaceRoot, resolved))
                return ToolResult.Error(context.ToolCallId,
                    $"安全限制: 搜索路径必须在 Workspace 内。请求路径 '{path}' 解析为 '{resolved}'，超出 Workspace '{workspaceRoot}'。请使用 Workspace 内的子目录路径（如 src/ 或 docs/）。");

            // 正则模式：预编译，枚举时用 * 匹配全部再由正则过滤
            Regex? regex = null;
            if (useRegex)
            {
                try { regex = new Regex(pattern, RegexOptions.Compiled | RegexOptions.IgnoreCase); }
                catch (ArgumentException ex)
                {
                    return ToolResult.Error(context.ToolCallId, $"正则表达式无效: {ex.Message}");
                }
            }

            var effectiveGlob = useRegex ? "*" : pattern;
            var collected = new List<string>();
            var filesScanned = 0;
            var startTime = Stopwatch.GetTimestamp();
            var truncated = false;
            var timedOut = false;

            foreach (var file in ToolHelpers.EnumerateFilesSafe(resolved, ToolHelpers.MaxSearchDepth, ct, effectiveGlob))
            {
                if (ct.IsCancellationRequested)
                {
                    timedOut = true;
                    break;
                }
                if (collected.Count >= ToolHelpers.MaxSearchFileResults)
                {
                    truncated = true;
                    break;
                }
                if (filesScanned >= ToolHelpers.MaxSearchContentFilesScanned)
                {
                    truncated = true;
                    break;
                }
                if (Stopwatch.GetElapsedTime(startTime).TotalSeconds > ToolHelpers.MaxSearchContentTimeSec)
                {
                    truncated = true;
                    timedOut = true;
                    break;
                }

                filesScanned++;

                if (ToolHelpers.IsInSearchProtectedDirectory(file, resolved))
                    continue;
                // 工作区文档过滤（根目录四文档不可搜索）
                if (ToolHelpers.IsWorkspaceDocFile(workspaceRoot, file))
                    continue;
                if (!includeIgnored && ToolHelpers.IsInIgnoredDirectory(file, resolved))
                    continue;

                // 正则模式：过滤文件名
                if (regex is not null && !regex.IsMatch(Path.GetFileName(file)))
                    continue;

                collected.Add(file);
            }

            if (ct.IsCancellationRequested)
                timedOut = true;

            var files = collected.Take(ToolHelpers.MaxSearchFileResults)
                .Select(f => new
                {
                    name = Path.GetFileName(f),
                    relativePath = Path.GetRelativePath(resolved, f).Replace('\\', '/'),
                    size = ToolHelpers.TryGetFileSize(f)
                })
                .ToArray();

            // 键名剥离：结构一致（≥5 个）的文件对象合并为 {keys, values} 大对象，减少重复键名占用的文本
            var strippedFiles = KeyStripper.Strip(JsonSerializer.SerializeToNode(files) as JsonArray ?? new JsonArray());

            return new
            {
                pattern,
                directory = resolved,
                totalCount = filesScanned,
                returnedCount = files.Length,
                truncated,
                timedOut,
                filesScanned,
                limit = ToolHelpers.MaxSearchFileResults,
                ignoredPatterns = includeIgnored ? Array.Empty<string>() : ToolHelpers.IgnoredDirs.ToArray(),
                files = strippedFiles
            };
        }
        catch (OperationCanceledException)
        {
            return ToolResult.Error(context.ToolCallId, "文件搜索超时，请缩小搜索目录范围后重试");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"搜索文件失败: {ex.Message}");
        }
    }

    [ToolFunction("全文搜索文件内容。返回命中行+前后各 2 行的文本窗口。预算模式：总返回内容 ≤3000 字符、单条条目 ≤100 字符（含元信息）、文本窗口 ≤50 字符，超出截断返回。path 必须为 Workspace 内的子目录路径（如 src/ 或 docs/），禁止使用 / 或 C:\\ 等驱动器根路径。搜索有文件数量（2000）和时间（30s）上限，超出则截断返回，请缩小 path 范围以获得完整结果。useRegex=true 时 query 作为正则表达式匹配行内容。")]
    public static object SearchContent(
        [ToolParameter("搜索关键词或正则表达式（useRegex=true 时）")] string query,
        [ToolParameter("搜索起始目录，必须是 Workspace 内的相对子目录（如 src/、docs/），禁止使用 / 或 . 等宽泛路径")] string path = ".",
        [ToolParameter("是否包含噪声目录")] bool includeIgnored = false,
        [ToolParameter("是否将 query 作为正则表达式匹配行内容")] bool useRegex = false,
        ToolCallContext context = null!,
        CancellationToken ct = default)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolved = ToolHelpers.ResolvePath(workspaceRoot, path);
            if (!Directory.Exists(resolved))
                return ToolResult.Error(context.ToolCallId, $"目录不存在: {path}");

            if (!ToolHelpers.IsInsideWorkspace(workspaceRoot, resolved))
                return ToolResult.Error(context.ToolCallId,
                    $"安全限制: 搜索路径必须在 Workspace 内。请求路径 '{path}' 解析为 '{resolved}'，超出 Workspace '{workspaceRoot}'。请使用 Workspace 内的子目录路径（如 src/ 或 docs/）。");

            // 正则模式：预编译
            Regex? regex = null;
            if (useRegex)
            {
                try { regex = new Regex(query, RegexOptions.Compiled | RegexOptions.IgnoreCase); }
                catch (ArgumentException ex)
                {
                    return ToolResult.Error(context.ToolCallId, $"正则表达式无效: {ex.Message}");
                }
            }

            var results = new List<ToolHelpers.SearchHit>();
            var filesScanned = 0;
            var startTime = Stopwatch.GetTimestamp();
            var truncated = false;
            var timedOut = false;
            var budgetRemaining = ToolHelpers.MaxSearchBudgetChars;

            foreach (var file in ToolHelpers.EnumerateFilesSafe(resolved, ToolHelpers.MaxSearchDepth, ct))
            {
                // 协作取消：框架超时（默认 60s）或外部取消
                if (ct.IsCancellationRequested)
                {
                    timedOut = true;
                    break;
                }

                // 结果数上限
                if (results.Count >= ToolHelpers.MaxSearchContentMatches)
                {
                    truncated = true;
                    break;
                }

                // 扫描文件数上限
                if (filesScanned >= ToolHelpers.MaxSearchContentFilesScanned)
                {
                    truncated = true;
                    break;
                }

                // 工具内时间预算
                if (Stopwatch.GetElapsedTime(startTime).TotalSeconds > ToolHelpers.MaxSearchContentTimeSec)
                {
                    truncated = true;
                    timedOut = true;
                    break;
                }

                filesScanned++;

                // 目录过滤（受保护目录 + 噪声目录，.ams/skills 允许搜索）
                if (ToolHelpers.IsInSearchProtectedDirectory(file, resolved))
                    continue;
                // 工作区文档过滤（根目录四文档不可搜索）
                if (ToolHelpers.IsWorkspaceDocFile(workspaceRoot, file))
                    continue;
                if (!includeIgnored && ToolHelpers.IsInIgnoredDirectory(file, resolved))
                    continue;

                // 跳过大文件
                if (ToolHelpers.TryGetFileSize(file) is { } fileSize && fileSize > ToolHelpers.MaxSearchContentFileSize)
                    continue;

                // 二进制文件过滤
                if (ToolHelpers.IsBinaryFile(file))
                    continue;

                // 预算耗尽（剩余 < 100）：立即停止收集，杜绝半截条目
                if (!ToolHelpers.SearchInFile(file, query, regex, resolved, results, ref budgetRemaining, ct))
                {
                    truncated = true;
                    break;
                }
            }

            if (ct.IsCancellationRequested)
                timedOut = true;

            // 键名剥离：结构一致（≥5 个）的命中对象合并为 {keys, values} 大对象，减少重复键名占用的文本
            var matches = results.Take(ToolHelpers.MaxSearchContentMatches)
                .Select(r => new
                {
                    file = r.RelativePath,
                    lineNumber = r.LineNumber,
                    matchLine = r.MatchLine,
                    before = r.Before.ToArray(),
                    after = r.After.ToArray()
                })
                .ToArray();
            var strippedMatches = KeyStripper.Strip(JsonSerializer.SerializeToNode(matches) as JsonArray ?? new JsonArray());

            return new
            {
                query,
                directory = resolved,
                totalReturned = results.Count,
                truncated,
                timedOut,
                filesScanned,
                limit = ToolHelpers.MaxSearchContentMatches,
                budget = ToolHelpers.MaxSearchBudgetChars,
                budgetUsed = ToolHelpers.MaxSearchBudgetChars - budgetRemaining,
                matches = strippedMatches
            };
        }
        catch (OperationCanceledException)
        {
            return ToolResult.Error(context.ToolCallId, "内容搜索超时，请缩小搜索目录范围后重试");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"内容搜索失败: {ex.Message}");
        }
    }
}
