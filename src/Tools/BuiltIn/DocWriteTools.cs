using System.Text;

using Orange.Ams.Modules;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 主 agent 文档写入工具集（doc-write 包）。
/// 给"无编辑"的主 agent 提供受限的文档写入能力：仅允许 .md/.txt 后缀、
/// 仅允许文档区集合（.ams/context/、.ams-docs/、docs/ 及子目录、工作区根目录直属），
/// 排除工作区四文档（USER/PROJECT/COMMUNICATION/RULE.md）。
/// 可见性由主 agent 专属的可见性贡献者控制（子 agent 不可见）。
/// </summary>
[ToolPackage("doc-write")]
public static class DocWriteTools
{
    /// <summary>
    /// 创建或覆盖文档。仅 .md/.txt 后缀、仅文档区路径。
    /// </summary>
    [ToolFunction("创建或覆盖文档（仅 .md/.txt 后缀，仅限文档区：.ams/context/、.ams-docs/、docs/ 及子目录、工作区根目录直属）。路径基于工作区根目录。")]
    public static object WriteDoc(
        [ToolParameter("文档路径（相对工作区根目录）")] string path,
        [ToolParameter("文档内容")] string content,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolved = ToolHelpers.ResolvePath(workspaceRoot, path);
            ToolHelpers.RequireInsideDocArea(workspaceRoot, resolved, path);
            ToolHelpers.EnsureParentDirectory(resolved);

            // 记录操作前磁盘内容（已存在时读取全文；新建为 null）
            var oldContent = File.Exists(resolved) ? ToolHelpers.ReadAllTextWithShare(resolved) : null;

            // 覆盖已有非空文件时，自适应原始行尾风格
            if (File.Exists(resolved) && new FileInfo(resolved).Length > 0)
            {
                var fileLineEnding = ToolHelpers.DetectLineEndingFromFile(resolved);
                content = ToolHelpers.NormalizeLineEndings(content, fileLineEnding);
            }

            // 原子写入：临时文件 + File.Move
            var tempPath = resolved + ".tmp";
            File.WriteAllText(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, resolved, overwrite: true);

            // 修改成功后再投递文件操作（模块不存在时跳过快照记录，不阻塞文件操作）
            context.Agent.GetModule<FileHistoryModule>()?.ApplyOperation(resolved, new FileOperation
            {
                Type = OperationType.Write,
                Content = content,
                Patch = oldContent,
                AgentId = context.Agent.Id.ToString("N"),
                DelegationId = FileHistoryModule.ResolveCurrentDelegationId(context.Agent),
                ToolName = "doc-write_WriteDoc",
            }, oldContent);

            return new { path = resolved, action = "written", bytes = Encoding.UTF8.GetByteCount(content) };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"写入文档失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 补丁式替换文档内容。oldText 必须唯一匹配，不得包含行号标记。仅 .md/.txt 后缀、仅文档区路径。
    /// </summary>
    [ToolFunction("补丁式替换文档内容（oldText 唯一匹配，仅 .md/.txt 后缀，仅限文档区）。路径基于工作区根目录。")]
    public static object ReplaceInDoc(
        [ToolParameter("文档路径（相对工作区根目录）")] string path,
        [ToolParameter("被替换的文本")] string oldText,
        [ToolParameter("替换后的文本")] string newText,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolved = ToolHelpers.ResolvePath(workspaceRoot, path);
            ToolHelpers.RequireInsideDocArea(workspaceRoot, resolved, path);

            if (!File.Exists(resolved))
                return ToolResult.Error(context.ToolCallId, $"文件不存在: {path}");

            if (ToolHelpers.ContainsLineNumberMarkers(oldText))
                return ToolResult.Error(context.ToolCallId,
                    "oldText 包含观察层行号标记（L{number}| ），请去掉行号标记后重试。行号标记不属于文件真实内容。");

            var content = ToolHelpers.ReadAllTextWithShare(resolved);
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
            var replaceTempPath = resolved + ".tmp";
            File.WriteAllText(replaceTempPath, content.Replace(matchedOldText, normalizedNewText),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(replaceTempPath, resolved, overwrite: true);

            // 修改成功后再投递文件操作（content 为修改前内容，作为外来修改检测基准）
            context.Agent.GetModule<FileHistoryModule>()?.ApplyOperation(resolved, new FileOperation
            {
                Type = OperationType.Replace,
                OldText = matchedOldText,
                NewText = normalizedNewText,
                AgentId = context.Agent.Id.ToString("N"),
                DelegationId = FileHistoryModule.ResolveCurrentDelegationId(context.Agent),
                ToolName = "doc-write_ReplaceInDoc",
            }, content);

            return new { path = resolved, action = "replaced", occurrences = 1 };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"替换文档内容失败: {ex.Message}");
        }
    }
}
