using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Orange.Ams.Modules;
using Orange.Ams.Serialization;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 文件历史工具集——静态类，提供文件操作的列出、撤销与委托级撤销工具。
/// 经 ToolReflectionScanner.ScanType 注册。可见性由 FileHistoryModule 门控
/// （有操作记录时可见 UndoFileChange/ListFileOperations；有活跃委托时叠加 UndoDelegation）。
/// 工具内错误 catch 后返回 ToolResult.Error（不抛异常）。
/// </summary>
[ToolPackage("file-history")]
public static class FileHistoryTools
{
    // ═══════════════════════════════════════════
    //  文件历史工具（3 个）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 撤销文件最近一次修改（单文件撤销）。仅允许撤销当前 agent 自己产生的操作；
    /// 逆操作将恢复磁盘内容并置入 redo 栈（供后续重放）。
    /// </summary>
    [ToolFunction("撤销指定文件的最近一次修改，恢复到修改前的状态。仅允许撤销当前 agent 自己产生的操作（委托产生的操作请用 UndoDelegation）。")]
    public static object UndoFileChange(
        [ToolParameter("文件路径，撤销该文件最近一次修改")] string filePath,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModule<FileHistoryModule>();
            if (module is null)
                return ToolResult.Error(context.ToolCallId, "文件历史模块未启用");

            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolvedPath = Path.IsPathRooted(filePath)
                ? Path.GetFullPath(filePath)
                : Path.GetFullPath(Path.Combine(workspaceRoot, filePath));

            var (restoredPath, errorMessage) = module.UndoFile(resolvedPath, context.Agent.Id.ToString("N"));

            if (errorMessage is not null)
                return ToolResult.Error(context.ToolCallId, errorMessage);

            var relativePath = Path.GetRelativePath(workspaceRoot, restoredPath!).Replace('\\', '/');

            return new
            {
                success = true,
                message = $"已撤销: {relativePath}",
                restoredFilePath = relativePath,
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"撤销文件修改失败: {ex.Message}");
        }
    }

    // 返回量上限：多文件场景 50 条 / 2000 字符（剥离后判断，超限报错，R2）；单文件场景 2000 字符滚动截断（R4）
    private const int MaxListOperations = 50;
    private const int MaxListChars = 2000;

    /// <summary>
    /// 列出文件操作记录。filePath 必选，接受目录（递归含子目录）或文件路径两种形式；
    /// useRegex=true 时文件路径最后一段作正则匹配文件名（只匹配 basename）。
    /// 结果集仅涉及 1 个文件时按滚动截断（R4）返回——从最新往旧贪婪累计，剥离后 JSON 超 2000 字即丢弃更旧条目（truncated=true，不报错）；
    /// 多文件时受硬编码上限约束（50 条 / 2000 字符，剥离后判断），超限报错引导缩小范围。
    /// </summary>
    [ToolFunction("列出文件操作记录。每次文件修改（WriteFile/ReplaceInFile/DeleteFile）都会被记录。filePath 必选，接受目录（递归扫描该目录树）或文件路径；useRegex=true 时文件路径最后一段作为正则表达式匹配文件名。结果集仅涉及 1 个文件时返回滚动截断后的最近操作（超 2000 字符自动丢弃更旧条目，truncated=true）；涉及多文件时返回超过 50 条或文本超过 2000 字符将报错，请缩小范围（指定子目录或文件）后重试。")]
    public static object ListFileOperations(
        [ToolParameter("目录或文件路径（必选）。目录形式递归列出该目录树内全部文件的操作；文件路径形式仅列出该文件的操作；useRegex=true 时最后一段作为正则匹配文件名")] string filePath,
        [ToolParameter("是否将文件路径最后一段作为正则表达式匹配文件名（默认 false）")] bool useRegex = false,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModule<FileHistoryModule>();
            if (module is null)
                return ToolResult.Error(context.ToolCallId, "文件历史模块未启用");

            if (string.IsNullOrWhiteSpace(filePath))
                return ToolResult.Error(context.ToolCallId, "必须给定 filePath（目录或文件）");

            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            // Q-I1：工具层拿全量，内存过滤（模块层 ListOperations 不动）
            var allOperations = module.ListOperations(null);

            List<(string FilePath, FileHistoryModule.OperationSummary Summary)> matched;
            if (useRegex)
            {
                // 正则模式：仅以 '/' 为路径分隔符解析目录（正则中的 '\' 如 \d 不参与路径切分）
                var lastSlash = filePath.LastIndexOf('/');
                var dirPart = lastSlash >= 0 ? filePath[..lastSlash] : ".";
                var pattern = lastSlash >= 0 ? filePath[(lastSlash + 1)..] : filePath;
                if (string.IsNullOrWhiteSpace(pattern))
                    return ToolResult.Error(context.ToolCallId, "正则表达式无效: 文件路径最后一段为空");

                Regex regex;
                try { regex = new Regex(pattern, RegexOptions.Compiled | RegexOptions.IgnoreCase); }
                catch (ArgumentException ex)
                {
                    return ToolResult.Error(context.ToolCallId, $"正则表达式无效: {ex.Message}");
                }

                var dirResolved = ToolHelpers.ResolvePath(workspaceRoot, dirPart);
                if (!ToolHelpers.IsInsideWorkspace(workspaceRoot, dirResolved))
                    return ToolResult.Error(context.ToolCallId,
                        $"安全限制: 搜索路径必须在 Workspace 内。请求路径 '{filePath}' 解析为 '{dirResolved}'，超出 Workspace '{workspaceRoot}'。");

                matched = allOperations
                    .Where(o => IsPathUnderDir(o.FilePath, dirResolved) && regex.IsMatch(Path.GetFileName(o.FilePath)))
                    .ToList();
            }
            else
            {
                var resolvedPath = ToolHelpers.ResolvePath(workspaceRoot, filePath);
                if (!ToolHelpers.IsInsideWorkspace(workspaceRoot, resolvedPath))
                    return ToolResult.Error(context.ToolCallId,
                        $"安全限制: 搜索路径必须在 Workspace 内。请求路径 '{filePath}' 解析为 '{resolvedPath}'，超出 Workspace '{workspaceRoot}'。请使用 Workspace 内的目录或文件路径。");

                if (Directory.Exists(resolvedPath))
                {
                    // 目录：递归前缀匹配
                    matched = allOperations.Where(o => IsPathUnderDir(o.FilePath, resolvedPath)).ToList();
                }
                else if (File.Exists(resolvedPath))
                {
                    // 单文件：精确匹配
                    var fullPath = Path.GetFullPath(resolvedPath);
                    matched = allOperations
                        .Where(o => string.Equals(Path.GetFullPath(o.FilePath), fullPath, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                }
                else
                {
                    return ToolResult.Error(context.ToolCallId, $"路径不存在: {filePath}");
                }
            }

            // 单文件判定（Q11-a）：结果集涉及文件数 ≤1 即单文件（useRegex 恰好匹配 1 个文件同样适用）
            var isSingleFile = matched
                .Select(o => o.FilePath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count() <= 1;

            // 硬编码上限：操作数（仅多文件场景；单文件 undo 栈 ≤ MaxStackSize=20 必然不触发，I2-b 跳过）
            if (!isSingleFile && matched.Count > MaxListOperations)
                return ToolResult.Error(context.ToolCallId,
                    $"文件操作记录过多（{matched.Count} 条 > 上限 {MaxListOperations}），请缩小 filePath 范围（指定子目录或文件）");

            var entries = matched
                .Select(o => new
                {
                    filePath = Path.GetRelativePath(workspaceRoot, o.FilePath).Replace('\\', '/'),
                    type = o.Summary.Type,
                    agentId = o.Summary.AgentId,
                    delegationId = o.Summary.DelegationId,
                    timestamp = o.Summary.Timestamp.ToString("O"),
                    toolName = o.Summary.ToolName,
                    description = o.Summary.Description,
                    canUndo = o.Summary.CanUndo,
                    canUndoReason = o.Summary.CanUndoReason,
                })
                .ToArray();

            JsonNode operations;
            var truncated = false;
            if (isSingleFile)
            {
                // 单文件：滚动截断（R4）——从最新往旧贪婪累计，剥离后 JSON 超 2000 字即丢弃更旧条目（I1-a 逐条累计重算）
                JsonArray? stripped = null;
                for (var i = 0; i < entries.Length; i++)
                {
                    var candidate = entries.Take(i + 1).ToArray();
                    var s = KeyStripper.Strip(JsonSerializer.SerializeToNode(candidate) as JsonArray ?? new JsonArray());
                    if (s.ToJsonString().Length <= MaxListChars || i == 0)
                    {
                        stripped = s; // 至少保留最新 1 条
                    }
                    else
                    {
                        truncated = true;
                        break;
                    }
                }

                operations = stripped ?? new JsonArray();
            }
            else
            {
                // 多文件：键名剥离后字符上限（R2，超限报错引导缩小范围）
                var stripped = KeyStripper.Strip(JsonSerializer.SerializeToNode(entries) as JsonArray ?? new JsonArray());
                var jsonText = stripped.ToJsonString();
                if (jsonText.Length > MaxListChars)
                    return ToolResult.Error(context.ToolCallId,
                        $"操作记录文本过长（{jsonText.Length} 字符 > 上限 {MaxListChars}），请缩小 filePath 范围（指定子目录或文件）");

                operations = stripped;
            }

            return new
            {
                totalCount = matched.Count,
                operations,
                truncated,
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"列出文件操作失败: {ex.Message}");
        }
    }

    /// <summary>判断文件绝对路径是否在目录树内（不含目录自身，大小写不敏感）。</summary>
    private static bool IsPathUnderDir(string fileAbsPath, string dirAbsPath)
    {
        var fullFile = Path.GetFullPath(fileAbsPath);
        var fullDir = Path.GetFullPath(dirAbsPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return fullFile.StartsWith(fullDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 委托级批量撤销：撤销指定委托（DelegationId）产生的全部文件操作。
    /// recursive=true 时沿活跃委托树递归撤销该委托及其全部子孙委托的操作。
    /// 仅委托的父 agent（或委托子树所有者）可执行；无权限时返回错误。
    /// </summary>
    [ToolFunction("撤销指定委托产生的全部文件操作（跨文件批量）。仅委托的父 agent 可执行，权限校验失败时返回错误。recursive=true 时递归撤销该委托及其全部子孙委托产生的操作。")]
    public static object UndoDelegation(
        [ToolParameter("委托 ID（DelegationId）")] string delegationId,
        [ToolParameter("是否递归撤销该委托及其全部子孙委托产生的操作（默认 false，仅该委托自身）")] bool recursive = false,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModule<FileHistoryModule>();
            if (module is null)
                return ToolResult.Error(context.ToolCallId, "文件历史模块未启用");

            var (undoneCount, messages) = module.UndoDelegation(delegationId, context.Agent, recursive);

            if (undoneCount == 0 && messages.Any(m => m.StartsWith("无权限", StringComparison.Ordinal)))
                return ToolResult.Error(context.ToolCallId, messages.First(m => m.StartsWith("无权限", StringComparison.Ordinal)));

            return new
            {
                success = true,
                undoneCount,
                messages = messages.ToArray(),
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"委托级撤销失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 批量撤销：按路径前缀（pathPrefix）与/或时间起点（from）筛选，按全局 LIFO 连续撤销。
    /// 授权受撤销作用域约束（自身委托子树递归到底层）；越权操作挡路即停止对应文件，不误撤。
    /// </summary>
    [ToolFunction("批量撤销文件操作。可选 pathPrefix（目录前缀，撤销该目录树内文件的全部现存操作）与 from（ISO 8601 时间，撤销该时间点及之后的操作、回到该时刻状态），可单独或组合。仅能撤销当前 agent 及其委托子树（递归到底层）产生的操作，作用域外操作会停止对应文件。")]
    public static object BatchUndo(
        [ToolParameter("目录前缀（可选），撤销该路径及其子目录内文件的全部现存操作")] string? pathPrefix = null,
        [ToolParameter("时间起点（可选，ISO 8601），撤销该时间点及之后的所有操作")] string? from = null,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModule<FileHistoryModule>();
            if (module is null)
                return ToolResult.Error(context.ToolCallId, "文件历史模块未启用");

            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;

            // pathPrefix 解析为绝对路径前缀（若提供）
            string? resolvedPrefix = null;
            if (!string.IsNullOrEmpty(pathPrefix))
            {
                resolvedPrefix = Path.IsPathRooted(pathPrefix)
                    ? Path.GetFullPath(pathPrefix)
                    : Path.GetFullPath(Path.Combine(workspaceRoot, pathPrefix));
            }

            // from 解析为 UTC（若提供，含边界）
            DateTime? fromUtc = null;
            if (!string.IsNullOrEmpty(from))
            {
                if (!DateTime.TryParse(from, null,
                        System.Globalization.DateTimeStyles.AdjustToUniversal
                        | System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed))
                    return ToolResult.Error(context.ToolCallId, "from 参数格式无效，应为 ISO 8601 时间");
                fromUtc = parsed;
            }

            var (undoneCount, messages) = module.RunBatchUndo(context.Agent, resolvedPrefix, fromUtc, null);

            return new
            {
                success = true,
                undoneCount,
                messages = messages.ToArray(),
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"批量撤销失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 撤销全局最近 N 条文件操作（按时间倒序）。授权受撤销作用域约束；作用域外操作停止对应文件。
    /// </summary>
    [ToolFunction("撤销全局最近 N 条文件操作（按时间倒序）。仅撤销当前 agent 及其委托子树（递归到底层）产生的操作，作用域外操作会停止对应文件。")]
    public static object UndoLast(
        [ToolParameter("撤销条数（大于 0）")] int count,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModule<FileHistoryModule>();
            if (module is null)
                return ToolResult.Error(context.ToolCallId, "文件历史模块未启用");

            var (undoneCount, messages) = module.RunBatchUndo(context.Agent, null, null, count);

            return new
            {
                success = true,
                undoneCount,
                messages = messages.ToArray(),
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"撤销最近操作失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 重做指定文件的最近一次撤销（恢复撤销前的状态）。授权受撤销作用域约束。
    /// </summary>
    [ToolFunction("重做指定文件的最近一次撤销（恢复撤销前的状态）。仅能重做当前 agent 及其委托子树（递归到底层）产生的操作。")]
    public static object RedoFileChange(
        [ToolParameter("文件路径，重做该文件最近一次撤销")] string filePath,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModule<FileHistoryModule>();
            if (module is null)
                return ToolResult.Error(context.ToolCallId, "文件历史模块未启用");

            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolvedPath = Path.IsPathRooted(filePath)
                ? Path.GetFullPath(filePath)
                : Path.GetFullPath(Path.Combine(workspaceRoot, filePath));

            var (restoredPath, errorMessage) = module.RedoFile(resolvedPath, context.Agent);

            if (errorMessage is not null)
                return ToolResult.Error(context.ToolCallId, errorMessage);

            var relativePath = Path.GetRelativePath(workspaceRoot, restoredPath!).Replace('\\', '/');

            return new
            {
                success = true,
                message = $"已重做: {relativePath}",
                restoredFilePath = relativePath,
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"重做文件修改失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 全局重做最近 N 条文件操作（按时间倒序，与 UndoLast 对称）。授权受撤销作用域约束。
    /// </summary>
    [ToolFunction("全局重做最近 N 条文件操作（按时间倒序，与 UndoLast 对称）。仅能重做当前 agent 及其委托子树（递归到底层）产生的操作。")]
    public static object RedoLast(
        [ToolParameter("重做条数（大于 0）")] int count,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModule<FileHistoryModule>();
            if (module is null)
                return ToolResult.Error(context.ToolCallId, "文件历史模块未启用");

            var (redoneCount, messages) = module.RedoLast(count, context.Agent);

            return new
            {
                success = true,
                redoneCount,
                messages = messages.ToArray(),
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"全局重做失败: {ex.Message}");
        }
    }
}
