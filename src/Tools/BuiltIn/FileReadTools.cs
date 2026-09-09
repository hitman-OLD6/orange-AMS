using Orange.Ams.Modules;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 文件阅读窗口工具集（file-window 包，2026-08-09 工具包拆分；2026-08-28 阅读工具二次拆包由 file-read 改名）。
/// 打开/调整/关闭文件阅读窗口。不持有状态，所有运行时信息从 ToolCallContext 获取。
/// 与 file-read 包（传统直接阅读 ReadFile）由 enableFileWindow 配置二选一启用。
/// </summary>
[ToolPackage("file-window")]
public static class FileReadTools
{
    [ToolFunction("打开文件阅读窗口。按行定位，窗口内容存入上下文模块并自动追踪文件变更，仅返回操作提示。")]
    public static object OpenFileWindow(
        [ToolParameter("文件路径")] string path,
        [ToolParameter("起始行号，默认 1")] int startLine = 1,
        [ToolParameter("窗口行数，默认 120，最大 300")] int lineCount = ToolHelpers.DefaultWindowLines,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolved = ToolHelpers.ResolvePath(workspaceRoot, path);

            // 工作区边界：读也限工作区内（读写对称，路径边界裁定 2026-08-09 QI10-a）
            if (!ToolHelpers.IsInsideWorkspace(workspaceRoot, resolved))
                return ToolResult.Error(context.ToolCallId, $"文件不存在: {path}");
            // 受保护目录（archives；tkb 为 TKB 移除后保留的防御性拦截）：静默拒绝。.ams/context/ 允许读取（CONTEXT 只读）
            if (ToolHelpers.IsInReadProtectedDirectory(resolved, workspaceRoot))
                return ToolResult.Error(context.ToolCallId, $"文件不存在: {path}");
            // 工作区文档保护：只能经 workspace-doc_OpenWorkspaceDoc 访问（静默拒绝）
            if (ToolHelpers.IsWorkspaceDocFile(workspaceRoot, resolved))
                return ToolResult.Error(context.ToolCallId, $"文件不存在: {path}");

            if (!File.Exists(resolved))
                return ToolResult.Error(context.ToolCallId, $"文件不存在: {path}");

            if (ToolHelpers.IsBinaryFile(resolved))
                return ToolResult.Error(context.ToolCallId, $"二进制文件不支持文本窗口打开: {path}");

            if (lineCount < 1) lineCount = ToolHelpers.DefaultWindowLines;
            if (lineCount > ToolHelpers.MaxWindowLines) lineCount = ToolHelpers.MaxWindowLines;

            var (totalLines, lines) = ToolHelpers.ReadLines(resolved, startLine, lineCount);
            if (totalLines == 0)
                return ToolResult.Error(context.ToolCallId, $"文件为空: {path}");

            if (startLine < 1) startLine = 1;
            if (startLine > totalLines) startLine = totalLines;

            var encoding = ToolHelpers.DetectEncoding(resolved);
            var endLine = Math.Min(startLine + lines.Count - 1, totalLines);
            var windowId = Guid.NewGuid().ToString("N")[..12];
            var originalContent = string.Join("\n", lines);

            var module = new FileWindowModule(windowId, resolved, workspaceRoot, startLine, lineCount, totalLines, encoding);
            module.LoadWindow(originalContent);

            // 记录最新窗口相关工具调用的 ParseResultEntry BuildId（用于上下文注入定位）
            if (context.ParseEntryBuildId is not null)
                module.UpdateLatestToolEntryBuildId(context.ParseEntryBuildId);

            // 两处注册（ADR 0041：不再注册工具可见性贡献者，file-read 包由 Role 白名单常驻）
            module.Register(context.Agent);
            context.Agent.ContextManager!.RegisterContributor(module);

            // 重叠合并：新窗口吞并旧窗口（行范围有一行重叠即合并，连锁迭代）
            var merged = MergeOverlappingWindows(module, context);

            return new
            {
                success = true,
                message = $"窗口已打开: {Path.GetFileName(resolved)} 行{startLine}-{endLine}/{totalLines}",
                windowId,
                merged = merged.Select(m => new { windowId = m.WindowId, filePath = m.FilePath, startLine = m.StartLine, endLine = m.EndLine }).ToArray()
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"打开文件窗口失败: {ex.Message}");
        }
    }

    [ToolFunction("调整文件阅读窗口范围。仅允许扩大（新范围包含旧范围，超集）或缩小（新范围为旧范围子集）；与当前范围无包含关系的移动将被拒绝并提示改用 OpenFileWindow 新开窗口。对失效窗口返回错误。")]
    public static object AdjustFileWindow(
        [ToolParameter("窗口 ID")] string windowId,
        [ToolParameter("目标起始行号，与 lineCount 构成新范围；新范围须为当前范围的超集（扩大）或子集（缩小），否则拒绝")] int startLine,
        [ToolParameter("窗口行数，可选。默认保持当前行数")] int? lineCount = null,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModules<FileWindowModule>()
                .FirstOrDefault(m => m.WindowId == windowId);
            if (module is null)
                return ToolResult.Error(context.ToolCallId, $"文件窗口不存在: {windowId}");

            if (module.IsStale)
                return ToolResult.Error(context.ToolCallId, $"窗口已失效，无法调整: {windowId}。请关闭后重新打开。");

            var adjustedLineCount = lineCount ?? module.LineCount;
            if (adjustedLineCount < 1) adjustedLineCount = ToolHelpers.DefaultWindowLines;
            if (adjustedLineCount > ToolHelpers.MaxWindowLines) adjustedLineCount = ToolHelpers.MaxWindowLines;

            if (startLine < 1) startLine = 1;
            if (startLine > module.TotalLines) startLine = module.TotalLines;

            var (totalLines, lines) = ToolHelpers.ReadLines(module.FilePath, startLine, adjustedLineCount);
            var endLine = Math.Min(startLine + lines.Count - 1, totalLines);
            var originalContent = string.Join("\n", lines);

            // 范围包含关系校验（2026-08-13）：仅允许扩大（超集）或缩小（子集）。
            // 与当前范围无包含关系的"移动"（含单行重叠跳转）破坏阅读连续性，会诱发 agent 来回调整死循环，一律拒绝，应新开窗口。
            var oldEndLine = Math.Min(module.StartLine + module.LineCount - 1, module.TotalLines);
            var isSuperset = startLine <= module.StartLine && endLine >= oldEndLine;
            var isSubset = startLine >= module.StartLine && endLine <= oldEndLine;
            if (!isSuperset && !isSubset)
            {
                return ToolResult.Error(context.ToolCallId,
                    $"调整窗口失败: 目标范围 {startLine}-{endLine} 与当前范围 {module.StartLine}-{oldEndLine} 无包含关系，仅允许扩大或缩小。"
                    + $"如需阅读不连续位置，请调用 OpenFileWindow 新开窗口: {Path.GetFileName(module.FilePath)}");
            }

            module.AdjustWindow(originalContent, startLine, adjustedLineCount, totalLines);

            // 更新最新窗口相关工具调用的 ParseResultEntry BuildId（窗口位置跟随调整调用）
            if (context.ParseEntryBuildId is not null)
                module.UpdateLatestToolEntryBuildId(context.ParseEntryBuildId);

            // 重叠合并：调整后窗口吞并重叠旧窗口
            var merged = MergeOverlappingWindows(module, context);

            return new
            {
                success = true,
                message = $"窗口已调整: {Path.GetFileName(module.FilePath)} 行{startLine}-{endLine}/{totalLines}",
                windowId,
                merged = merged.Select(m => new { windowId = m.WindowId, filePath = m.FilePath, startLine = m.StartLine, endLine = m.EndLine }).ToArray()
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"调整文件窗口失败: {ex.Message}");
        }
    }

    [ToolFunction("关闭文件阅读窗口，永久遗忘窗口内容，返回窗口元数据（文件名、行范围、关闭原因）。")]
    public static object CloseFileWindow(
        [ToolParameter("窗口 ID")] string windowId,
        [ToolParameter("关闭原因（简短说明为何关闭此窗口）")] string reason,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModules<FileWindowModule>()
                .FirstOrDefault(m => m.WindowId == windowId);
            if (module is null)
                return ToolResult.Error(context.ToolCallId, $"文件窗口不存在: {windowId}");

            var relativePath = Path.GetRelativePath(context.Agent.Config!.WorkspaceRoot, module.FilePath).Replace('\\', '/');
            var endLine = Math.Min(module.StartLine + module.LineCount - 1, module.TotalLines);

            // 元数据快照（模块将删除，先取快照）
            var metadata = new
            {
                windowId = module.WindowId,
                relativePath,
                startLine = module.StartLine,
                endLine,
                totalLines = module.TotalLines,
                encoding = module.Encoding,
                reason
            };

            // 从两处注销（ADR 0041：不再注销工具可见性贡献者）
            context.Agent.ContextManager!.UnregisterContributor(module);
            context.Agent.RemoveModule(module);

            return new
            {
                success = true,
                message = $"窗口已关闭: {Path.GetFileName(module.FilePath)}（原因: {reason}）",
                window = metadata
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"关闭文件窗口失败: {ex.Message}");
        }
    }

    /// <summary>被吞并窗口元数据（内部，返回值映射为 camelCase 匿名对象）。</summary>
    private sealed record MergedWindowInfo(string WindowId, string FilePath, int StartLine, int EndLine);

    /// <summary>
    /// 重叠合并：主体窗口（新打开/调整的窗口）吞并行范围与之重叠的旧窗口。
    /// 同一文件 + 行区间有交集即合并，合并产物继续参与扫描（连锁合并迭代直到无重叠）。
    /// Stale 旧窗口跳过（行号不可信）；并集超过 MaxWindowLines 或重读失败时跳过（保留两窗口）。
    /// 合并后主体窗口内容 = 磁盘重读并集 [minStart, maxEnd]，LatestToolEntryBuildId 不变（保持当前调用定位）。
    /// </summary>
    private static List<MergedWindowInfo> MergeOverlappingWindows(FileWindowModule primary, ToolCallContext context)
    {
        var merged = new List<MergedWindowInfo>();

        // 连锁合并：每次吞并后主体范围扩大，需重新扫描直到无重叠
        var mergedAny = true;
        while (mergedAny)
        {
            mergedAny = false;

            foreach (var other in context.Agent.GetModules<FileWindowModule>().ToList())
            {
                if (ReferenceEquals(other, primary)) continue;
                if (other.IsStale) continue; // Stale 行号不可信，不参与合并
                if (!PathEquals(other.FilePath, primary.FilePath)) continue;

                var primaryEnd = primary.StartLine + primary.LineCount - 1;
                var otherEnd = other.StartLine + other.LineCount - 1;

                // 行区间无交集 → 不重叠
                if (primary.StartLine > otherEnd || primaryEnd < other.StartLine) continue;

                var newStart = Math.Min(primary.StartLine, other.StartLine);
                var newEnd = Math.Max(primaryEnd, otherEnd);
                var newLineCount = newEnd - newStart + 1;

                // 并集超上限 → 不合并（接受重复）
                if (newLineCount > ToolHelpers.MaxWindowLines) continue;

                // 从磁盘重读并集范围（合并窗口内容 = 磁盘原文，无重复中间行）
                int totalLines;
                List<string> lines;
                try
                {
                    (totalLines, lines) = ToolHelpers.ReadLines(primary.FilePath, newStart, newLineCount);
                }
                catch
                {
                    continue; // 重读失败 → 放弃本次合并，保留两窗口原状
                }
                if (totalLines == 0 || lines.Count == 0)
                    continue;

                var newContent = string.Join("\n", lines);
                primary.AdjustWindow(newContent, newStart, newLineCount, totalLines);

                // 注销旧窗口（复用 CloseFileWindow 注销模式；FileWindowModule 无 OnDestroy/System）
                context.Agent.ContextManager!.UnregisterContributor(other);
                context.Agent.RemoveModule(other);

                var relativePath = Path.GetRelativePath(context.Agent.Config!.WorkspaceRoot, other.FilePath).Replace('\\', '/');
                merged.Add(new MergedWindowInfo(other.WindowId, relativePath, other.StartLine, otherEnd));

                mergedAny = true;
                break; // 主体范围已变，重新扫描
            }
        }

        return merged;
    }

    /// <summary>忽略大小写、去尾分隔符的路径相等比较。</summary>
    private static bool PathEquals(string a, string b)
        => string.Equals(
            Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
}
