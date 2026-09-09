namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 传统直接阅读工具集（file-read 包，2026-08-28 阅读工具二次拆包，ADR 0042）。
/// 以 tool 返回值形式返回文件内容（原始文本，无行号标记），不创建 FileWindowModule、不注入上下文、不追踪文件变更。
/// 与 file-window 包（窗口化阅读）由 enableFileWindow 配置二选一启用：默认（false）启用本包、禁用 file-window。
/// </summary>
[ToolPackage("file-read")]
public static class ReadFileTools
{
    /// <summary>
    /// 直接阅读文件内容（tool 返回值形式）。按行定位返回指定范围的原始文本（无行号标记，可直接复制进编辑工具），不创建文件窗口。
    /// 校验与 OpenFileWindow 一致：工作区边界 / 受保护目录 / 工作区四文档 / 二进制文件。
    /// </summary>
    [ToolFunction("直接阅读文件内容（tool 返回值形式）。按行定位返回指定范围的原始文本（无 L{n}| 行号标记，可直接用于 ReplaceInFile/WriteFile），不创建文件窗口。")]
    public static object ReadFile(
        [ToolParameter("文件路径")] string path,
        [ToolParameter("起始行号，默认 1")] int startLine = 1,
        [ToolParameter("行数，默认 120，最大 500")] int lineCount = ToolHelpers.DefaultWindowLines,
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
                return ToolResult.Error(context.ToolCallId, $"二进制文件不支持文本阅读: {path}");

            if (lineCount < 1) lineCount = ToolHelpers.DefaultWindowLines;
            if (lineCount > ToolHelpers.MaxWindowLines) lineCount = ToolHelpers.MaxWindowLines;
            if (startLine < 1) startLine = 1;

            var (totalLines, lines) = ToolHelpers.ReadLines(resolved, startLine, lineCount);
            if (totalLines == 0)
                return ToolResult.Error(context.ToolCallId, $"文件为空: {path}");

            // 起始行超出文件范围：钳制到末行并重读（保证返回非空窗口）
            if (startLine > totalLines)
            {
                startLine = totalLines;
                (totalLines, lines) = ToolHelpers.ReadLines(resolved, startLine, lineCount);
            }

            var endLine = Math.Min(startLine + lines.Count - 1, totalLines);
            var content = string.Join("\n", lines);

            return new
            {
                path = resolved,
                startLine,
                endLine,
                totalLines,
                content
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"阅读文件失败: {ex.Message}");
        }
    }
}
