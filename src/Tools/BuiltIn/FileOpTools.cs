using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Orange.Ams.Modules;
using Orange.Ams.Serialization;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 文件编辑与目录操作工具集（file-op 包，2026-08-09 工具包拆分）。
/// 写入/替换/删除文件、列举/创建目录。不持有状态，所有运行时信息从 ToolCallContext 获取。
/// </summary>
[ToolPackage("file-op")]
public static class FileOpTools
{
    [ToolFunction("创建新文件或覆盖已有文件内容。路径使用相对路径（基于 Workspace 根目录），仅在 Workspace 内可用。")]
    public static object WriteFile(
        [ToolParameter("文件路径")] string path,
        [ToolParameter("文件内容")] string content,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolved = ToolHelpers.ResolvePath(workspaceRoot, path);
            ToolHelpers.RequireInsideWorkspace(workspaceRoot, resolved, path);
            ToolHelpers.RequireNotProtected(workspaceRoot, resolved, path);
            ToolHelpers.EnsureParentDirectory(resolved);

            // 记录操作前磁盘内容（已存在时读取全文；新建为 null）
            var oldContent = File.Exists(resolved) ? ToolHelpers.ReadAllTextWithShare(resolved) : null;

            // 覆盖已有非空文件时，自适应原始行尾风格
            if (File.Exists(resolved) && new FileInfo(resolved).Length > 0)
            {
                var fileLineEnding = ToolHelpers.DetectLineEndingFromFile(resolved);
                content = ToolHelpers.NormalizeLineEndings(content, fileLineEnding);
            }

            // 原子写入：临时文件 + File.Move（避免并发读取到写入一半的内容）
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
                ToolName = "file-op_WriteFile",
            }, oldContent);

            return new { path = resolved, action = "written", bytes = Encoding.UTF8.GetByteCount(content) };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"写入文件失败: {ex.Message}");
        }
    }

    [ToolFunction("补丁式替换文件内容。oldText 必须唯一匹配，不得包含行号标记。")]
    public static object ReplaceInFile(
        [ToolParameter("文件路径")] string path,
        [ToolParameter("被替换的文本")] string oldText,
        [ToolParameter("替换后的文本")] string newText,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolved = ToolHelpers.ResolvePath(workspaceRoot, path);
            ToolHelpers.RequireInsideWorkspace(workspaceRoot, resolved, path);
            ToolHelpers.RequireNotProtected(workspaceRoot, resolved, path);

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

            // 优先用原样变体（用户行尾已与文件一致），否则用归一化变体
            var (matchedOldText, matchedCount) = countOriginal > 0
                ? (oldText, countOriginal)
                : (normalizedOldText, countNormalized);

            if (matchedCount == 0)
                return ToolResult.Error(context.ToolCallId, "替换失败: oldText 在文件中未找到匹配内容");
            if (matchedCount > 1)
                return ToolResult.Error(context.ToolCallId,
                    $"替换失败: oldText 在文件中匹配到 {matchedCount} 处，不唯一。请扩大 oldText 范围使其唯一。");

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
                ToolName = "file-op_ReplaceInFile",
            }, content);

            return new { path = resolved, action = "replaced", occurrences = 1 };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"替换文件内容失败: {ex.Message}");
        }
    }

    [ToolFunction("列举目录内容。支持有限递归（最大深度 3）和条目数限制（最大 100）。查找特定文件时建议优先使用 SearchFiles 按文件名搜索，而非递归列举整个目录树。")]
    public static object ListDirectory(
        [ToolParameter("目录路径，默认当前目录")] string path = ".",
        [ToolParameter("最大递归深度，1=仅当前目录（默认），最大 3")] int maxDepth = 1,
        [ToolParameter("最大返回条目数，最大 100")] int maxEntries = ToolHelpers.MaxListDirectoryEntries,
        [ToolParameter("是否包含噪声目录")] bool includeIgnored = false,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolved = ToolHelpers.ResolvePath(workspaceRoot, path);
            if (!Directory.Exists(resolved))
                return ToolResult.Error(context.ToolCallId, $"目录不存在: {path}");

            if (!ToolHelpers.IsInsideWorkspace(workspaceRoot, resolved))
                return ToolResult.Error(context.ToolCallId,
                    $"安全限制: 路径必须在 Workspace 内。请求路径 '{path}' 解析为 '{resolved}'，超出 Workspace '{workspaceRoot}'。");

            // 参数钳制
            if (maxDepth < 1) maxDepth = 1;
            if (maxDepth > ToolHelpers.MaxListDirDepth) maxDepth = ToolHelpers.MaxListDirDepth;
            if (maxEntries < 1) maxEntries = 1;
            if (maxEntries > ToolHelpers.MaxListDirectoryEntries) maxEntries = ToolHelpers.MaxListDirectoryEntries;

            var entries = new List<(string Path, bool IsDirectory)>();
            var truncated = false;
            var stack = new Stack<(string Dir, int Depth)>();
            stack.Push((resolved, 0));

            while (stack.Count > 0 && !truncated)
            {
                var (dir, depth) = stack.Pop();

                string[]? dirEntries;
                try { dirEntries = Directory.GetFileSystemEntries(dir); }
                catch (UnauthorizedAccessException) { continue; }
                catch (DirectoryNotFoundException) { continue; }

                foreach (var entry in dirEntries)
                {
                    if (entries.Count >= maxEntries)
                    {
                        truncated = true;
                        break;
                    }

                    // 过滤受保护目录（.ams/skills 允许列举，其余 .ams 子目录过滤）
                    if (ToolHelpers.IsInSearchProtectedDirectory(entry, resolved))
                        continue;
                    // 过滤工作区文档（根目录四文档，仅经工作区文档工具访问）
                    if (ToolHelpers.IsWorkspaceDocFile(workspaceRoot, entry))
                        continue;
                    // 过滤噪声目录
                    if (!includeIgnored && ToolHelpers.IsInIgnoredDirectory(entry, resolved))
                        continue;

                    bool isDir;
                    try { isDir = Directory.Exists(entry); }
                    catch { isDir = false; }

                    entries.Add((entry, isDir));

                    // 递归进入子目录（深度受限）
                    if (isDir && depth < maxDepth)
                        stack.Push((entry, depth + 1));
                }
            }

            var result = entries
                .Select(e => new
                {
                    name = Path.GetFileName(e.Path),
                    isDirectory = e.IsDirectory,
                    relativePath = Path.GetRelativePath(resolved, e.Path).Replace('\\', '/')
                })
                .ToArray();

            // 键名剥离：结构一致（≥5 个）的条目对象合并为 {keys, values} 大对象，减少重复键名占用的文本
            var stripped = KeyStripper.Strip(JsonSerializer.SerializeToNode(result) as JsonArray ?? new JsonArray());

            return new
            {
                directory = resolved,
                maxDepth,
                totalCount = entries.Count,
                returnedCount = result.Length,
                truncated,
                limit = maxEntries,
                ignoredPatterns = includeIgnored ? Array.Empty<string>() : ToolHelpers.IgnoredDirs.ToArray(),
                entries = stripped
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"列举目录失败: {ex.Message}");
        }
    }

    [ToolFunction("创建目录。仅在 Workspace 内可用。")]
    public static object CreateDirectory(
        [ToolParameter("目录路径")] string path,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolved = ToolHelpers.ResolvePath(workspaceRoot, path);
            ToolHelpers.RequireInsideWorkspace(workspaceRoot, resolved, path);
            ToolHelpers.RequireNotProtected(workspaceRoot, resolved, path);
            Directory.CreateDirectory(resolved);
            return new { path = resolved, action = "created" };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"创建目录失败: {ex.Message}");
        }
    }

    [ToolFunction("删除文件。仅在 Workspace 内可用。")]
    public static object DeleteFile(
        [ToolParameter("文件路径")] string path,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolved = ToolHelpers.ResolvePath(workspaceRoot, path);
            ToolHelpers.RequireInsideWorkspace(workspaceRoot, resolved, path);
            ToolHelpers.RequireNotProtected(workspaceRoot, resolved, path);
            if (!File.Exists(resolved))
                return ToolResult.Error(context.ToolCallId, $"文件不存在: {path}");

            // 记录操作前磁盘内容：二进制文件 Patch=null（Q14），文本文件读全文
            var oldContent = ToolHelpers.IsBinaryFile(resolved) ? null : ToolHelpers.ReadAllTextWithShare(resolved);

            File.Delete(resolved);

            // 修改成功后再投递文件操作
            context.Agent.GetModule<FileHistoryModule>()?.ApplyOperation(resolved, new FileOperation
            {
                Type = OperationType.Delete,
                Patch = oldContent,
                AgentId = context.Agent.Id.ToString("N"),
                DelegationId = FileHistoryModule.ResolveCurrentDelegationId(context.Agent),
                ToolName = "file-op_DeleteFile",
            }, oldContent);

            return new { path = resolved, action = "deleted" };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"删除文件失败: {ex.Message}");
        }
    }
}
