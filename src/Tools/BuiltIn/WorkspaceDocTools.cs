using System.Text;

using Orange.Ams.Modules;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 工作区文档编辑工具集（basis 包，项目模式）——受限编辑工作区根目录的四个工作区文档
/// （USER/PROJECT/COMMUNICATION/RULE.md）。仅接受文档名（大小写不敏感）索引唯一文件，不暴露任意路径。
/// 仅在项目模式（projectMode=true）下注册；非项目模式由 ToolBindingService 过滤不注册。
/// </summary>
[ToolPackage("workspace-doc")]
public static class WorkspaceDocTools
{
    private const int DefaultWindowLines = 120;

    /// <summary>
    /// 打开工作区文档阅读窗口。文档名为 USER/PROJECT/COMMUNICATION/RULE（大小写不敏感），
    /// 按名索引工作区根目录的唯一文件。
    /// ADR 0042：文件窗口启用开关（enableFileWindow=false）时不分流为直接返回文档全文（不创建 FileWindowModule）。
    /// </summary>
    [ToolFunction("打开工作区文档阅读窗口。文档名为 USER/PROJECT/COMMUNICATION/RULE（大小写不敏感），按名索引工作区根目录的唯一文件。文件窗口启用（enableFileWindow=true）时创建窗口；禁用时直接返回文档全文。")]
    public static object OpenWorkspaceDoc(
        [ToolParameter("文档名（USER/PROJECT/COMMUNICATION/RULE）")] string docName,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var filePath = ResolveDocFile(context, docName, out var canonical);
            if (filePath is null)
                return ToolResult.Error(context.ToolCallId, $"工作区文档不存在或未匹配: {docName}（可选: USER/PROJECT/COMMUNICATION/RULE）");
            if (!File.Exists(filePath))
                return ToolResult.Error(context.ToolCallId, $"工作区文档不存在: {canonical}.md");

            if (ToolHelpers.IsBinaryFile(filePath))
                return ToolResult.Error(context.ToolCallId, $"二进制文件不支持文本窗口打开: {canonical}.md");

            // ADR 0042：文件窗口禁用（enableFileWindow=false）→ 直接返回文档全文（不创建 FileWindowModule）
            if (context.Agent.ToolRegistry?.FileWindowEnabled != true)
            {
                var docContent = ToolHelpers.ReadAllTextWithShare(filePath);
                var docTotalLines = docContent.Length == 0 ? 0
                    : docContent.Count(c => c == '\n') + (docContent.EndsWith('\n') ? 0 : 1);
                return new { success = true, docName = canonical, path = filePath, totalLines = docTotalLines, content = docContent };
            }

            var (totalLines, lines) = ToolHelpers.ReadLines(filePath, 1, DefaultWindowLines);
            if (totalLines == 0)
                return ToolResult.Error(context.ToolCallId, $"文件为空: {canonical}.md");

            var encoding = ToolHelpers.DetectEncoding(filePath);
            var endLine = Math.Min(lines.Count, totalLines);
            var windowId = Guid.NewGuid().ToString("N")[..12];
            var originalContent = string.Join("\n", lines);

            var module = new FileWindowModule(windowId, filePath, workspaceRoot, 1, lines.Count, totalLines, encoding);
            module.LoadWindow(originalContent);

            // 记录最新窗口相关工具调用的 ParseResultEntry BuildId（用于上下文注入定位）
            if (context.ParseEntryBuildId is not null)
                module.UpdateLatestToolEntryBuildId(context.ParseEntryBuildId);

            // 两处注册（ADR 0041：不再注册工具可见性贡献者）
            module.Register(context.Agent);
            context.Agent.ContextManager!.RegisterContributor(module);

            return new { success = true, message = $"工作区文档窗口已打开: {canonical}.md 行1-{endLine}/{totalLines}", windowId };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"打开工作区文档失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 补丁式替换工作区文档内容。oldText 必须唯一匹配，不得包含行号标记。
    /// 文档名为 USER/PROJECT/COMMUNICATION/RULE（大小写不敏感）。
    /// </summary>
    [ToolFunction("补丁式替换工作区文档内容。oldText 必须唯一匹配，不得包含行号标记。文档名为 USER/PROJECT/COMMUNICATION/RULE（大小写不敏感）。")]
    public static object ReplaceWorkspaceDoc(
        [ToolParameter("文档名（USER/PROJECT/COMMUNICATION/RULE）")] string docName,
        [ToolParameter("被替换的文本")] string oldText,
        [ToolParameter("替换后的文本")] string newText,
        ToolCallContext context = null!)
    {
        try
        {
            var filePath = ResolveDocFile(context, docName, out var canonical);
            if (filePath is null)
                return ToolResult.Error(context.ToolCallId, $"工作区文档不存在或未匹配: {docName}（可选: USER/PROJECT/COMMUNICATION/RULE）");
            if (!File.Exists(filePath))
                return ToolResult.Error(context.ToolCallId, $"工作区文档不存在: {canonical}.md");

            if (ToolHelpers.ContainsLineNumberMarkers(oldText))
                return ToolResult.Error(context.ToolCallId,
                    "oldText 包含观察层行号标记（L{number}| ），请去掉行号标记后重试。行号标记不属于文件真实内容。");

            var content = ToolHelpers.ReadAllTextWithShare(filePath);
            var fileLineEnding = ToolHelpers.DetectLineEnding(content);

            // 双变体匹配：原样 + 归一化到文件行尾风格
            var normalizedOldText = ToolHelpers.NormalizeLineEndings(oldText, fileLineEnding);
            var countOriginal = ToolHelpers.CountOccurrences(content, oldText);
            var countNormalized = oldText != normalizedOldText
                ? ToolHelpers.CountOccurrences(content, normalizedOldText)
                : 0;

            var (matchedOldText, matchedCount) = countOriginal > 0
                ? (oldText, countOriginal)
                : (normalizedOldText, countNormalized);

            if (matchedCount == 0)
                return ToolResult.Error(context.ToolCallId, "替换失败: oldText 在文档中未找到匹配内容");
            if (matchedCount > 1)
                return ToolResult.Error(context.ToolCallId,
                    $"替换失败: oldText 在文档中匹配到 {matchedCount} 处，不唯一。请扩大 oldText 范围使其唯一。");

            var normalizedNewText = ToolHelpers.NormalizeLineEndings(newText, fileLineEnding);
            // 原子写入：临时文件 + File.Move
            var tempPath = filePath + ".tmp";
            File.WriteAllText(tempPath, content.Replace(matchedOldText, normalizedNewText),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, filePath, overwrite: true);

            // 修改成功后再投递文件操作（content 为修改前内容，作为外来修改检测基准）
            context.Agent.GetModule<FileHistoryModule>()?.ApplyOperation(filePath, new FileOperation
            {
                Type = OperationType.Replace,
                OldText = matchedOldText,
                NewText = normalizedNewText,
                AgentId = context.Agent.Id.ToString("N"),
                DelegationId = FileHistoryModule.ResolveCurrentDelegationId(context.Agent),
                ToolName = "workspace-doc_ReplaceWorkspaceDoc",
            }, content);

            return new { path = filePath, action = "replaced", occurrences = 1 };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"替换工作区文档失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 整体重写工作区文档内容。文档名为 USER/PROJECT/COMMUNICATION/RULE（大小写不敏感）。
    /// </summary>
    [ToolFunction("整体重写工作区文档内容。文档名为 USER/PROJECT/COMMUNICATION/RULE（大小写不敏感）。")]
    public static object RewriteWorkspaceDoc(
        [ToolParameter("文档名（USER/PROJECT/COMMUNICATION/RULE）")] string docName,
        [ToolParameter("文档内容")] string content,
        ToolCallContext context = null!)
    {
        try
        {
            var filePath = ResolveDocFile(context, docName, out var canonical);
            if (filePath is null)
                return ToolResult.Error(context.ToolCallId, $"工作区文档不存在或未匹配: {docName}（可选: USER/PROJECT/COMMUNICATION/RULE）");

            // 记录操作前磁盘内容（已存在时读取全文；新建为 null）
            var oldContent = File.Exists(filePath) ? ToolHelpers.ReadAllTextWithShare(filePath) : null;

            // 覆盖已有非空文件时，自适应原始行尾风格
            if (File.Exists(filePath) && new FileInfo(filePath).Length > 0)
            {
                var fileLineEnding = ToolHelpers.DetectLineEndingFromFile(filePath);
                content = ToolHelpers.NormalizeLineEndings(content, fileLineEnding);
            }

            ToolHelpers.EnsureParentDirectory(filePath);
            // 原子写入：临时文件 + File.Move
            var tempPath = filePath + ".tmp";
            File.WriteAllText(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, filePath, overwrite: true);

            // 修改成功后再投递文件操作
            context.Agent.GetModule<FileHistoryModule>()?.ApplyOperation(filePath, new FileOperation
            {
                Type = OperationType.Write,
                Content = content,
                Patch = oldContent,
                AgentId = context.Agent.Id.ToString("N"),
                DelegationId = FileHistoryModule.ResolveCurrentDelegationId(context.Agent),
                ToolName = "workspace-doc_RewriteWorkspaceDoc",
            }, oldContent);

            return new { path = filePath, action = "written", bytes = Encoding.UTF8.GetByteCount(content) };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"重写工作区文档失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 关闭全部工作区文档阅读窗口（USER/PROJECT/COMMUNICATION/RULE 文档对应的窗口）。
    /// ADR 0042：文件窗口启用开关（enableFileWindow=false）时无窗口可关，no-op。
    /// </summary>
    [ToolFunction("关闭全部工作区文档阅读窗口（USER/PROJECT/COMMUNICATION/RULE 文档对应的窗口），返回关闭的窗口列表。文件窗口禁用（enableFileWindow=false）时无窗口可关。")]
    public static object CloseWorkspaceDocWindows(
        ToolCallContext context = null!)
    {
        try
        {
            // ADR 0042：文件窗口禁用（enableFileWindow=false）→ 无窗口可关（no-op）
            if (context.Agent.ToolRegistry?.FileWindowEnabled != true)
                return new { success = true, closed = Array.Empty<string>() };

            var closed = new List<string>();
            foreach (var module in context.Agent.GetModules<FileWindowModule>().ToList())
            {
                if (WorkspaceModule.ResolveDocName(Path.GetFileNameWithoutExtension(module.FilePath)) is null)
                    continue; // 非工作区文档窗口，跳过

                var canonical = WorkspaceModule.ResolveDocName(Path.GetFileNameWithoutExtension(module.FilePath))!;
                closed.Add($"{canonical}.md");

                // 从两处注销
                context.Agent.ContextManager!.UnregisterContributor(module);
                context.Agent.RemoveModule(module);
            }

            return new { success = true, closed };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"关闭工作区文档窗口失败: {ex.Message}");
        }
    }

    /// <summary>解析工作区文档路径（大小写不敏感白名单匹配）。非法名返回 null 并给出规范名占位。</summary>
    private static string? ResolveDocFile(ToolCallContext context, string docName, out string canonical)
    {
        canonical = "";
        var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
        var filePath = WorkspaceModule.ResolveDocFile(workspaceRoot, docName);
        if (filePath is null) return null;
        canonical = WorkspaceModule.ResolveDocName(docName)!;
        return filePath;
    }
}
