#if false
// ═══════════════════════════════════════════
//  封存：旧内置基础工具集（2026-08-09 工具包拆分，动态工具静态化 ADR 0041）
//  拆分结果：
//    - file-read  → FileReadTools（OpenFileWindow/AdjustFileWindow/CloseFileWindow）
//    - file-op    → FileOpTools（WriteFile/ReplaceInFile/ListDirectory/CreateDirectory/DeleteFile）
//    - file-find  → FileFindTools（SearchFiles/SearchContent）
//    - workspace  → WorkspaceTools（GetWorkspaceInfo/GetCurrentTime）
//    - shell      → ShellTools（ExecuteShell）
//  共享辅助方法移入 ToolHelpers（internal static）。
//  全名迁移：file-read_OpenFileWindow → file-read_OpenFileWindow 等。
//  代码保留供追溯，不参与编译。
// ═══════════════════════════════════════════
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Orange.Ams.Modules;
using Orange.Ams.Serialization;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 内置基础工具集，静态类。提供文件窗口、文件编辑、目录操作、搜索、工作区信息和 Shell 执行能力。
/// 不持有状态，所有运行时信息从 ToolCallContext 获取。
/// </summary>
[ToolPackage("basis")]
public static class BasicTools
{
    // ── 安全阈值（沿用旧项目常量） ──
    private const int DefaultWindowLines = 120;
    private const int MaxWindowLines = 500;
    private const int MaxLineChars = 4000;
    private const int MaxSearchContentMatches = 50;
    private const int MaxSearchFileResults = 200;
    private const int MaxListDirectoryEntries = 100;
    private const int MaxStdoutChars = 20000;
    private const int MaxStderrChars = 10000;
    private const int DefaultShellTimeoutSec = 60;
    private const int MaxShellTimeoutSec = 300;
    private const int ContextBeforeAfterLines = 2;
    private const int BinaryCheckBytes = 4096;

    // ── Windows OEM 代码页 P/Invoke ──
    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    /// <summary>获取系统 OEM 编码（Windows 上为 OEM 代码页如 GBK=936，其他平台回退 UTF-8）。</summary>
    private static Encoding GetOemEncoding()
    {
        if (!OperatingSystem.IsWindows())
            return Encoding.UTF8;
        try
        {
            return Encoding.GetEncoding((int)GetOEMCP());
        }
        catch
        {
            return Encoding.UTF8;
        }
    }

    /// <summary>
    /// 智能解码 shell 输出：优先 UTF-8 严格解码，若包含无效字节序列则回退到系统 OEM 代码页。
    /// 解决 Windows 下 chcp 65001 对部分程序无效、输出仍为 GBK 导致乱码的问题。
    /// </summary>
    private static string SmartDecode(byte[] bytes)
    {
        if (bytes.Length == 0) return string.Empty;

        // 先尝试 UTF-8 严格解码（throwOnInvalidBytes=true）
        try
        {
            var strictUtf8 = new UTF8Encoding(false, true);
            return strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // UTF-8 严格解码失败 -> 字节不是 UTF-8，回退到 OEM 代码页（GBK 等）
            try
            {
                return GetOemEncoding().GetString(bytes);
            }
            catch
            {
                // OEM 也失败 -> 宽松 UTF-8（用替换字符兜底）
                return Encoding.UTF8.GetString(bytes);
            }
        }
    }

    /// <summary>从流中异步读取全部原始字节。</summary>
    private static async Task<byte[]> ReadAllBytesAsync(Stream stream, CancellationToken ct)
    {
        try
        {
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, ct);
            return ms.ToArray();
        }
        catch
        {
            return Array.Empty<byte>();
        }
    }

    // ── 搜索安全限制 ──
    private const int MaxSearchContentFilesScanned = 2000;   // 最多扫描文件数
    private const int MaxSearchContentTimeSec = 30;           // 工具内时间预算（秒）
    private const long MaxSearchContentFileSize = 1 * 1024 * 1024; // 1 MB，跳过更大文件
    private const int MaxSearchDepth = 10;                    // 搜索最大递归深度
    private const int MaxListDirDepth = 3;                    // ListDirectory 最大递归深度

    // ── SearchContent 预算模式 ──
    private const int MaxSearchBudgetChars = 3000;        // 返回内容总预算（字符）
    private const int MaxSearchEntryChars = 100;          // 单条条目上限（file:line: 窗口，含元信息）
    private const int MaxSearchWindowChars = 50;          // 文本窗口上限（字符）
    private const int MinSearchWindowChars = 20;          // 压缩后文本窗口下限（字符）
    private const int SearchBudgetStopRemaining = 100;    // 剩余预算阈值：剩余 < 100 立即停止收集

    // ── 噪声目录 ──
    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "bin", "obj", "node_modules", ".vs", ".idea", ".vscode",
        "TestResults", "packages", "dist", "build"
        // .ams 已移至受保护目录机制（ProtectedDirs），IsInIgnoredDirectory 不再处理 .ams
    };

    // ── 受保护目录（硬拦截，includeIgnored 不可绕过） ──
    // .ams 目录分层保护：
    //   - archives/ → 读写全拦截（归档敏感数据）；tkb/ → 保留拦截（TKB 存储已移除，防历史残留目录被读写）
    //   - context/ → 允许 OpenFileWindow 读取（CONTEXT 可读），写入拦截（仅 CONTEXT 工具可写）
    //   - skills/ → 禁止 OpenFileWindow 直接读取（skill 内容一律经 ReadSkill 受控注入，防对话历史中间读 skill）；
    //               仅允许搜索/列表（SearchableSubDirs），写入拦截（仅 skill 工具专用放行）
    private static readonly HashSet<string> ProtectedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ams"
    };

    /// <summary>.ams 下允许只读的子目录名（OpenFileWindow 可读取）。</summary>
    private static readonly HashSet<string> ReadableSubDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "context"
    };

    /// <summary>.ams 下允许搜索/列举的子目录名（ListDirectory/SearchContent/SearchFiles 可见）。</summary>
    private static readonly HashSet<string> SearchableSubDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "skills"
    };

    // ═══════════════════════════════════════════
    //  3.1 文件窗口工具（3 个）
    // ═══════════════════════════════════════════

    [ToolFunction("打开文件阅读窗口。按行定位，窗口内容存入上下文模块并自动追踪文件变更，仅返回操作提示。")]
    public static object OpenFileWindow(
        [ToolParameter("文件路径")] string path,
        [ToolParameter("起始行号，默认 1")] int startLine = 1,
        [ToolParameter("窗口行数，默认 120，最大 300")] int lineCount = DefaultWindowLines,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolved = ResolvePath(workspaceRoot, path);

            // 工作区边界：读也限工作区内（读写对称，路径边界裁定 2026-08-09 QI10-a）
            if (!IsInsideWorkspace(workspaceRoot, resolved))
                return ToolResult.Error(context.ToolCallId, $"文件不存在: {path}");
            // 受保护目录（archives；tkb 为 TKB 移除后保留的防御性拦截）：静默拒绝。.ams/context/ 允许读取（CONTEXT 只读）
            if (IsInReadProtectedDirectory(resolved, workspaceRoot))
                return ToolResult.Error(context.ToolCallId, $"文件不存在: {path}");
            // 工作区文档保护：只能经 workspace-doc_OpenWorkspaceDoc 访问（静默拒绝）
            if (IsWorkspaceDocFile(workspaceRoot, resolved))
                return ToolResult.Error(context.ToolCallId, $"文件不存在: {path}");

            if (!File.Exists(resolved))
                return ToolResult.Error(context.ToolCallId, $"文件不存在: {path}");

            if (IsBinaryFile(resolved))
                return ToolResult.Error(context.ToolCallId, $"二进制文件不支持文本窗口打开: {path}");

            if (lineCount < 1) lineCount = DefaultWindowLines;
            if (lineCount > MaxWindowLines) lineCount = MaxWindowLines;

            var (totalLines, lines) = ReadLines(resolved, startLine, lineCount);
            if (totalLines == 0)
                return ToolResult.Error(context.ToolCallId, $"文件为空: {path}");

            if (startLine < 1) startLine = 1;
            if (startLine > totalLines) startLine = totalLines;

            var encoding = DetectEncoding(resolved);
            var endLine = Math.Min(startLine + lines.Count - 1, totalLines);
            var windowId = Guid.NewGuid().ToString("N")[..12];
            var originalContent = string.Join("\n", lines);

            var module = new FileWindowModule(windowId, resolved, workspaceRoot, startLine, lineCount, totalLines, encoding);
            module.LoadWindow(originalContent);

            // 记录最新窗口相关工具调用的 ParseResultEntry BuildId（用于上下文注入定位）
            if (context.ParseEntryBuildId is not null)
                module.UpdateLatestToolEntryBuildId(context.ParseEntryBuildId);

            // 三处注册
            module.Register(context.Agent);
            context.Agent.ContextManager!.RegisterContributor(module);
            context.Agent.ToolRegistry!.RegisterVisibilityContributor(module);

            return new
            {
                success = true,
                message = $"窗口已打开: {Path.GetFileName(resolved)} 行{startLine}-{endLine}/{totalLines}",
                windowId
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"打开文件窗口失败: {ex.Message}");
        }
    }

    [ToolFunction("调整文件阅读窗口范围。扩大时新范围须包含旧范围（超集），缩小时新范围须为旧范围子集。禁止移动到不连续位置（应新开窗口）。对失效窗口返回错误。")]
    public static object AdjustFileWindow(
        [ToolParameter("窗口 ID")] string windowId,
        [ToolParameter("目标起始行号")] int startLine,
        [ToolParameter("窗口行数，可选")] int? lineCount = null,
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
            if (adjustedLineCount < 1) adjustedLineCount = DefaultWindowLines;
            if (adjustedLineCount > MaxWindowLines) adjustedLineCount = MaxWindowLines;

            if (startLine < 1) startLine = 1;
            if (startLine > module.TotalLines) startLine = module.TotalLines;

            var (totalLines, lines) = ReadLines(module.FilePath, startLine, adjustedLineCount);
            var endLine = Math.Min(startLine + lines.Count - 1, totalLines);
            var originalContent = string.Join("\n", lines);

            module.AdjustWindow(originalContent, startLine, adjustedLineCount, totalLines);

            // 更新最新窗口相关工具调用的 ParseResultEntry BuildId（窗口位置跟随调整调用）
            if (context.ParseEntryBuildId is not null)
                module.UpdateLatestToolEntryBuildId(context.ParseEntryBuildId);

            return new
            {
                success = true,
                message = $"窗口已调整: {Path.GetFileName(module.FilePath)} 行{startLine}-{endLine}/{totalLines}",
                windowId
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

            // 从三处注销
            context.Agent.ToolRegistry!.UnregisterVisibilityContributor(module);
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

    // ═══════════════════════════════════════════
    //  3.2 文件编辑工具（2 个）
    // ═══════════════════════════════════════════

    [ToolFunction("创建新文件或覆盖已有文件内容。路径使用相对路径（基于 Workspace 根目录），仅在 Workspace 内可用。")]
    public static object WriteFile(
        [ToolParameter("文件路径")] string path,
        [ToolParameter("文件内容")] string content,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolved = ResolvePath(workspaceRoot, path);
            RequireInsideWorkspace(workspaceRoot, resolved, path);
            RequireNotProtected(workspaceRoot, resolved, path);
            EnsureParentDirectory(resolved);

            // 记录操作前磁盘内容（已存在时读取全文；新建为 null）
            var oldContent = File.Exists(resolved) ? ReadAllTextWithShare(resolved) : null;

            // 覆盖已有非空文件时，自适应原始行尾风格
            if (File.Exists(resolved) && new FileInfo(resolved).Length > 0)
            {
                var fileLineEnding = DetectLineEndingFromFile(resolved);
                content = NormalizeLineEndings(content, fileLineEnding);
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
            var resolved = ResolvePath(workspaceRoot, path);
            RequireInsideWorkspace(workspaceRoot, resolved, path);
            RequireNotProtected(workspaceRoot, resolved, path);

            if (!File.Exists(resolved))
                return ToolResult.Error(context.ToolCallId, $"文件不存在: {path}");

            if (ContainsLineNumberMarkers(oldText))
                return ToolResult.Error(context.ToolCallId,
                    "oldText 包含观察层行号标记（L{number}| ），请去掉行号标记后重试。行号标记不属于文件真实内容。");

            var content = ReadAllTextWithShare(resolved);
            var fileLineEnding = DetectLineEnding(content);

            // 双变体匹配：原样 + 归一化到文件行尾风格
            var normalizedOldText = NormalizeLineEndings(oldText, fileLineEnding);
            var countOriginal = CountOccurrences(content, oldText);
            var countNormalized = oldText != normalizedOldText
                ? CountOccurrences(content, normalizedOldText)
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

            var normalizedNewText = NormalizeLineEndings(newText, fileLineEnding);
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

    // ═══════════════════════════════════════════
    //  3.3 目录操作工具（3 个）
    // ═══════════════════════════════════════════

    [ToolFunction("列举目录内容。支持有限递归（最大深度 3）和条目数限制（最大 100）。查找特定文件时建议优先使用 SearchFiles 按文件名搜索，而非递归列举整个目录树。")]
    public static object ListDirectory(
        [ToolParameter("目录路径，默认当前目录")] string path = ".",
        [ToolParameter("最大递归深度，1=仅当前目录（默认），最大 3")] int maxDepth = 1,
        [ToolParameter("最大返回条目数，最大 100")] int maxEntries = MaxListDirectoryEntries,
        [ToolParameter("是否包含噪声目录")] bool includeIgnored = false,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolved = ResolvePath(workspaceRoot, path);
            if (!Directory.Exists(resolved))
                return ToolResult.Error(context.ToolCallId, $"目录不存在: {path}");

            if (!IsInsideWorkspace(workspaceRoot, resolved))
                return ToolResult.Error(context.ToolCallId,
                    $"安全限制: 路径必须在 Workspace 内。请求路径 '{path}' 解析为 '{resolved}'，超出 Workspace '{workspaceRoot}'。");

            // 参数钳制
            if (maxDepth < 1) maxDepth = 1;
            if (maxDepth > MaxListDirDepth) maxDepth = MaxListDirDepth;
            if (maxEntries < 1) maxEntries = 1;
            if (maxEntries > MaxListDirectoryEntries) maxEntries = MaxListDirectoryEntries;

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
                    if (IsInSearchProtectedDirectory(entry, resolved))
                        continue;
                    // 过滤工作区文档（根目录四文档，仅经工作区文档工具访问）
                    if (IsWorkspaceDocFile(workspaceRoot, entry))
                        continue;
                    // 过滤噪声目录
                    if (!includeIgnored && IsInIgnoredDirectory(entry, resolved))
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
                ignoredPatterns = includeIgnored ? Array.Empty<string>() : IgnoredDirs.ToArray(),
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
            var resolved = ResolvePath(workspaceRoot, path);
            RequireInsideWorkspace(workspaceRoot, resolved, path);
            RequireNotProtected(workspaceRoot, resolved, path);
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
            var resolved = ResolvePath(workspaceRoot, path);
            RequireInsideWorkspace(workspaceRoot, resolved, path);
            RequireNotProtected(workspaceRoot, resolved, path);
            if (!File.Exists(resolved))
                return ToolResult.Error(context.ToolCallId, $"文件不存在: {path}");

            // 记录操作前磁盘内容：二进制文件 Patch=null（Q14），文本文件读全文
            var oldContent = IsBinaryFile(resolved) ? null : ReadAllTextWithShare(resolved);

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

    // ═══════════════════════════════════════════
    //  3.4 搜索工具（2 个）
    // ═══════════════════════════════════════════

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
            var resolved = ResolvePath(workspaceRoot, path);
            if (!Directory.Exists(resolved))
                return ToolResult.Error(context.ToolCallId, $"目录不存在: {path}");

            if (!IsInsideWorkspace(workspaceRoot, resolved))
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

            foreach (var file in EnumerateFilesSafe(resolved, MaxSearchDepth, ct, effectiveGlob))
            {
                if (ct.IsCancellationRequested)
                {
                    timedOut = true;
                    break;
                }
                if (collected.Count >= MaxSearchFileResults)
                {
                    truncated = true;
                    break;
                }
                if (filesScanned >= MaxSearchContentFilesScanned)
                {
                    truncated = true;
                    break;
                }
                if (Stopwatch.GetElapsedTime(startTime).TotalSeconds > MaxSearchContentTimeSec)
                {
                    truncated = true;
                    timedOut = true;
                    break;
                }

                filesScanned++;

                if (IsInSearchProtectedDirectory(file, resolved))
                    continue;
                // 工作区文档过滤（根目录四文档不可搜索）
                if (IsWorkspaceDocFile(workspaceRoot, file))
                    continue;
                if (!includeIgnored && IsInIgnoredDirectory(file, resolved))
                    continue;

                // 正则模式：过滤文件名
                if (regex is not null && !regex.IsMatch(Path.GetFileName(file)))
                    continue;

                collected.Add(file);
            }

            if (ct.IsCancellationRequested)
                timedOut = true;

            var files = collected.Take(MaxSearchFileResults)
                .Select(f => new
                {
                    name = Path.GetFileName(f),
                    relativePath = Path.GetRelativePath(resolved, f).Replace('\\', '/'),
                    size = TryGetFileSize(f)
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
                limit = MaxSearchFileResults,
                ignoredPatterns = includeIgnored ? Array.Empty<string>() : IgnoredDirs.ToArray(),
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
            var resolved = ResolvePath(workspaceRoot, path);
            if (!Directory.Exists(resolved))
                return ToolResult.Error(context.ToolCallId, $"目录不存在: {path}");

            if (!IsInsideWorkspace(workspaceRoot, resolved))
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

            var results = new List<SearchHit>();
            var filesScanned = 0;
            var startTime = Stopwatch.GetTimestamp();
            var truncated = false;
            var timedOut = false;
            var budgetRemaining = MaxSearchBudgetChars;

            foreach (var file in EnumerateFilesSafe(resolved, MaxSearchDepth, ct))
            {
                // 协作取消：框架超时（默认 60s）或外部取消
                if (ct.IsCancellationRequested)
                {
                    timedOut = true;
                    break;
                }

                // 结果数上限
                if (results.Count >= MaxSearchContentMatches)
                {
                    truncated = true;
                    break;
                }

                // 扫描文件数上限
                if (filesScanned >= MaxSearchContentFilesScanned)
                {
                    truncated = true;
                    break;
                }

                // 工具内时间预算
                if (Stopwatch.GetElapsedTime(startTime).TotalSeconds > MaxSearchContentTimeSec)
                {
                    truncated = true;
                    timedOut = true;
                    break;
                }

                filesScanned++;

                // 目录过滤（受保护目录 + 噪声目录，.ams/skills 允许搜索）
                if (IsInSearchProtectedDirectory(file, resolved))
                    continue;
                // 工作区文档过滤（根目录四文档不可搜索）
                if (IsWorkspaceDocFile(workspaceRoot, file))
                    continue;
                if (!includeIgnored && IsInIgnoredDirectory(file, resolved))
                    continue;

                // 跳过大文件
                if (TryGetFileSize(file) is { } fileSize && fileSize > MaxSearchContentFileSize)
                    continue;

                // 二进制文件过滤
                if (IsBinaryFile(file))
                    continue;

                // 预算耗尽（剩余 < 100）：立即停止收集，杜绝半截条目
                if (!SearchInFile(file, query, regex, resolved, results, ref budgetRemaining, ct))
                {
                    truncated = true;
                    break;
                }
            }

            if (ct.IsCancellationRequested)
                timedOut = true;

            // 键名剥离：结构一致（≥5 个）的命中对象合并为 {keys, values} 大对象，减少重复键名占用的文本
            var matches = results.Take(MaxSearchContentMatches)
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
                limit = MaxSearchContentMatches,
                budget = MaxSearchBudgetChars,
                budgetUsed = MaxSearchBudgetChars - budgetRemaining,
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

    // ═══════════════════════════════════════════
    //  3.5 信息工具（1 个）
    // ═══════════════════════════════════════════

    [ToolFunction("获取当前 Workspace 信息：根目录绝对路径、操作系统、顶层文件列表（不含内部管理系统文件）、已打开窗口。")]
    public static object GetWorkspaceInfo(ToolCallContext context = null!)
    {
        var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
        var windows = context.Agent.GetModules<FileWindowModule>();
        var absRoot = Path.GetFullPath(workspaceRoot);
        var exists = Directory.Exists(absRoot);
        var isWindows = OperatingSystem.IsWindows();

        // 顶层目录列表（帮助 LLM 快速了解项目结构，避免重复 ListDirectory）
        string[]? topEntries = null;
        if (exists)
        {
            try
            {
                topEntries = Directory.GetFileSystemEntries(absRoot)
                    .Where(p => !IsInProtectedDirectory(p, absRoot))
                    .Where(p => !IsWorkspaceDocFile(absRoot, p))
                    .Select(p =>
                    {
                        var name = Path.GetFileName(p);
                        return Directory.Exists(p) ? name + "/" : name;
                    })
                    .ToArray();
            }
            catch { /* 权限不足等忽略 */ }
        }

        return new
        {
            workspaceRoot = absRoot.Replace('\\', '/'),
            exists,
            os = isWindows ? "windows" : "linux",
            shellHint = isWindows
                ? "Use Windows commands (dir, type, findstr). Working directory is already workspaceRoot."
                : "Use Linux commands (ls, cat, grep). Working directory is already workspaceRoot.",
            topEntries = topEntries ?? Array.Empty<string>(),
            openWindows = windows.Select(w => new
            {
                windowId = w.WindowId,
                filePath = Path.GetRelativePath(absRoot, w.FilePath).Replace('\\', '/'),
                startLine = w.StartLine,
                lineCount = w.LineCount,
                totalLines = w.TotalLines,
                encoding = w.Encoding,
                state = w.State.ToString().ToLowerInvariant()
            }).ToArray()
        };
    }

    // ═══════════════════════════════════════════
    //  3.6 Shell 工具（1 个）
    // ═══════════════════════════════════════════

    [ToolFunction("执行系统命令。Windows 环境使用 cmd.exe（已自动设置 UTF-8 代码页），Linux 环境使用 bash。工作目录默认为 Workspace Root，无需手动 cd。建议优先使用跨平台命令（如 python -c）避免 Windows 命令兼容性问题。评估命令安全性后再调用。")]
    public static async Task<object> ExecuteShell(
        [ToolParameter("要执行的命令。工作目录已为 Workspace Root，文件路径用相对路径即可。Windows 注意：避免用 echo > 写文件（会误输出到 PRN 设备），改用 python -c；findstr 对部分路径模式匹配失败，建议用 python -c 替代")] string command,
        [ToolParameter("工作目录，可选，默认 Workspace Root")] string? workingDirectory = null,
        [ToolParameter("超时秒数，默认 60，最大 300")] int timeoutSeconds = DefaultShellTimeoutSec,
        ToolCallContext context = null!,
        CancellationToken ct = default)
    {
        var startTime = DateTime.UtcNow;
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var workDir = workingDirectory is not null
                ? Path.GetFullPath(workingDirectory)
                : workspaceRoot;

            if (timeoutSeconds < 1) timeoutSeconds = DefaultShellTimeoutSec;
            if (timeoutSeconds > MaxShellTimeoutSec) timeoutSeconds = MaxShellTimeoutSec;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            // Windows: 前置 chcp 65001 设置 UTF-8 代码页，避免 GBK/CLIXML 乱码
            var effectiveCommand = OperatingSystem.IsWindows()
                ? $"chcp 65001 > nul 2>&1 && {command}"
                : command;

            var psi = new ProcessStartInfo
            {
                FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/bash",
                Arguments = OperatingSystem.IsWindows() ? $"/c \"{effectiveCommand}\"" : $"-c \"{effectiveCommand}\"",
                WorkingDirectory = workDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("无法启动进程");

            // 从 BaseStream 读取原始字节，后续用 SmartDecode 智能解码
            // （不依赖 StandardOutputEncoding，避免 GBK 字节被强制按 UTF-8 解码导致乱码）
            var stdoutBytesTask = ReadAllBytesAsync(process.StandardOutput.BaseStream, cts.Token);
            var stderrBytesTask = ReadAllBytesAsync(process.StandardError.BaseStream, cts.Token);

            var timedOut = false;
            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                timedOut = true;
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
            }

            var stdoutBytes = await stdoutBytesTask;
            var stderrBytes = await stderrBytesTask;

            // 智能解码：UTF-8 优先，失败回退 OEM 代码页（GBK 等）
            var stdout = SmartDecode(stdoutBytes);
            var stderr = SmartDecode(stderrBytes);

            // 过滤 PowerShell CLIXML 乱码（Windows cmd.exe 调用 PowerShell 脚本时常见）
            stdout = FilterCliXml(stdout);
            stderr = FilterCliXml(stderr);

            var duration = DateTime.UtcNow - startTime;

            return new
            {
                command,
                workingDirectory = workDir,
                exitCode = timedOut ? -1 : process.ExitCode,
                stdout = TruncateString(stdout ?? "", MaxStdoutChars),
                stderr = TruncateString(stderr ?? "", MaxStderrChars),
                stdoutTruncated = (stdout?.Length ?? 0) > MaxStdoutChars,
                stderrTruncated = (stderr?.Length ?? 0) > MaxStderrChars,
                timedOut,
                durationMs = (long)duration.TotalMilliseconds
            };
        }
        catch (Exception ex)
        {
            // 进程启动失败等异常 → ToolResult.Error（G3）
            return ToolResult.Error(context.ToolCallId, $"执行命令失败: {ex.Message}");
        }
    }

    // ═══════════════════════════════════════════
    //  时间工具（basis 包，全名 workspace_GetCurrentTime）
    // ═══════════════════════════════════════════

    [ToolFunction("获取指定时区的当前日期和时间")]
    public static ToolResult GetCurrentTime(
        [ToolParameter("IANA 格式时区名（如 Asia/Shanghai、America/New_York）")] string timezone = "UTC",
        ToolCallContext context = null!)
    {
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById(timezone);
            var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
            var result = JsonSerializer.Serialize(new
            {
                datetime = now.ToString("yyyy-MM-dd HH:mm:ss zzz"),
                timezone = timezone,
            });
            return ToolResult.Success(context.ToolCallId, result);
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"无法找到时区 '{timezone}': {ex.Message}");
        }
    }

    // ═══════════════════════════════════════════
    //  通用辅助方法（private static）
    // ═══════════════════════════════════════════

    private static string ResolvePath(string workspaceRoot, string path)
    {
        if (Path.IsPathRooted(path))
            return Path.GetFullPath(path);
        return Path.GetFullPath(Path.Combine(workspaceRoot, path));
    }

    private static void RequireInsideWorkspace(string workspaceRoot, string resolvedPath, string originalPath)
    {
        var normalized = Path.GetFullPath(resolvedPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetFullPath(workspaceRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!normalized.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(normalized, root, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException(
                $"安全限制: 文件修改/删除操作仅允许在 Workspace 内执行。请求路径: {originalPath}");
        }
    }

    /// <summary>检查 resolvedPath 是否在 Workspace 内（不抛异常的布尔版本）。</summary>
    private static bool IsInsideWorkspace(string workspaceRoot, string resolvedPath)
    {
        var normalized = Path.GetFullPath(resolvedPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetFullPath(workspaceRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return normalized.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 安全递归枚举文件：基于栈的 DFS，支持深度限制、CancellationToken 协作取消、
    /// 自动跳过无权限/不存在的目录。惰性 yield，逐文件返回。
    /// </summary>
    private static IEnumerable<string> EnumerateFilesSafe(string root, int maxDepth, CancellationToken ct, string pattern = "*")
    {
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 0));

        while (stack.Count > 0)
        {
            if (ct.IsCancellationRequested)
                yield break;

            var (dir, depth) = stack.Pop();

            string[]? files = null;
            try { files = Directory.GetFiles(dir, pattern); }
            catch (UnauthorizedAccessException) { continue; }
            catch (DirectoryNotFoundException) { continue; }

            foreach (var f in files)
                yield return f;

            if (depth >= maxDepth)
                continue;

            string[]? subdirs = null;
            try { subdirs = Directory.GetDirectories(dir); }
            catch (UnauthorizedAccessException) { continue; }
            catch (DirectoryNotFoundException) { continue; }

            foreach (var sd in subdirs)
                stack.Push((sd, depth + 1));
        }
    }

    internal static bool IsBinaryFile(string path, int checkBytes = BinaryCheckBytes)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buffer = new byte[Math.Min(checkBytes, fs.Length)];
            var read = fs.Read(buffer, 0, buffer.Length);
            for (var i = 0; i < read; i++)
                if (buffer[i] == 0) return true;
            return false;
        }
        catch
        {
            return false;
        }
    }

    internal static string DetectEncoding(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bom = new byte[4];
            var read = fs.Read(bom, 0, Math.Min(4, (int)fs.Length));
            if (read >= 3 && bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF) return "UTF-8-BOM";
            if (read >= 2 && bom[0] == 0xFF && bom[1] == 0xFE) return "UTF-16-LE";
            if (read >= 2 && bom[0] == 0xFE && bom[1] == 0xFF) return "UTF-16-BE";
            return "UTF-8";
        }
        catch
        {
            return "UTF-8";
        }
    }

    internal static (int totalLines, List<string> lines) ReadLines(string path, int startLine, int lineCount)
    {
        var allLines = new List<string>();
        var targetLines = new List<string>();

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        var currentLine = 0;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            currentLine++;
            allLines.Add(line);
            if (currentLine >= startLine && currentLine < startLine + lineCount)
                targetLines.Add(line);
        }

        return (allLines.Count, targetLines);
    }

    /// <summary>并发安全读取文件全文（FileShare.ReadWrite，允许其他进程同时写入）。</summary>
    internal static string ReadAllTextWithShare(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    internal static bool ContainsLineNumberMarkers(string text)
    {
        return Regex.IsMatch(text, @"^\s*L\d+\|", RegexOptions.Multiline);
    }

    private static bool IsInIgnoredDirectory(string entryPath, string basePath)
    {
        var relative = Path.GetRelativePath(basePath, entryPath);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(p => IgnoredDirs.Contains(p));
    }

    /// <summary>检查路径是否在受保护目录内（.ams）。受保护目录对所有通用工具不可访问，includeIgnored 无法绕过。</summary>
    private static bool IsInProtectedDirectory(string entryPath, string basePath)
    {
        var relative = Path.GetRelativePath(basePath, entryPath);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(p => ProtectedDirs.Contains(p));
    }

    /// <summary>检查路径是否在不可读的受保护子目录内（.ams/archives/ 或 .ams/tkb/，后者为 TKB 移除后保留的防御性拦截）。.ams/context/ 与 .ams/skills/ 允许只读。</summary>
    private static bool IsInReadProtectedDirectory(string entryPath, string basePath)
    {
        var relative = Path.GetRelativePath(basePath, entryPath);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!parts.Any(p => ProtectedDirs.Contains(p)))
            return false;
        // .ams 内但不在可读子目录下 → 不可读
        var amsIndex = Array.FindIndex(parts, p => ProtectedDirs.Contains(p));
        if (amsIndex >= 0 && amsIndex + 1 < parts.Length && ReadableSubDirs.Contains(parts[amsIndex + 1]))
            return false; // .ams/context/ 或 .ams/skills/ → 可读
        return true; // .ams/archives/ 或 .ams/tkb/ 或 .ams/ → 不可读
    }

    /// <summary>检查路径是否在不可搜索的受保护子目录内。.ams/skills/ 允许搜索/列举，其余 .ams 子目录过滤（供 ListDirectory/SearchContent/SearchFiles 使用）。</summary>
    private static bool IsInSearchProtectedDirectory(string entryPath, string basePath)
    {
        var relative = Path.GetRelativePath(basePath, entryPath);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!parts.Any(p => ProtectedDirs.Contains(p)))
            return false;
        // .ams 内但不在可搜索子目录下 → 过滤
        var amsIndex = Array.FindIndex(parts, p => ProtectedDirs.Contains(p));
        if (amsIndex >= 0 && amsIndex + 1 < parts.Length && SearchableSubDirs.Contains(parts[amsIndex + 1]))
            return false; // .ams/skills/ → 可搜索
        return true; // .ams/context/、.ams/archives/、.ams/tkb/、.ams/ → 过滤
    }

    /// <summary>若路径在受保护目录内则抛 UnauthorizedAccessException，供写入/打开工具调用。</summary>
    private static void RequireNotProtected(string workspaceRoot, string resolvedPath, string originalPath)
    {
        if (IsInProtectedDirectory(resolvedPath, workspaceRoot))
            throw new UnauthorizedAccessException(
                $"受保护目录: {originalPath}");
        // 工作区文档保护：根目录下的四个工作区文档（USER/PROJECT/COMMUNICATION/RULE.md）
        // 只能经工作区文档工具（workspace-doc_OpenWorkspaceDoc 等）访问，通用读写工具一律拒绝
        if (IsWorkspaceDocFile(workspaceRoot, resolvedPath))
            throw new UnauthorizedAccessException(
                $"受保护工作区文档: {originalPath}（仅可通过 workspace-doc_OpenWorkspaceDoc 等工作区文档工具访问）");
    }

    /// <summary>
    /// 检查路径是否为工作区根目录下的四个工作区文档之一（USER/PROJECT/COMMUNICATION/RULE.md）。
    /// 仅拦截根目录直接子文件；子目录中的同名文件不受影响。
    /// </summary>
    internal static bool IsWorkspaceDocFile(string workspaceRoot, string filePath)
    {
        var fullRoot = Path.GetFullPath(workspaceRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullPath = Path.GetFullPath(filePath);
        var parentDir = Path.GetDirectoryName(fullPath);
        if (parentDir is null) return false;

        // 仅拦截工作区根目录下的直接子文件
        if (!string.Equals(Path.GetFullPath(parentDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                fullRoot, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.Equals(Path.GetExtension(fullPath), ".md", StringComparison.OrdinalIgnoreCase))
            return false;

        return Modules.WorkspaceModule.ResolveDocName(Path.GetFileNameWithoutExtension(fullPath)) is not null;
    }

    /// <summary>
    /// 过滤 PowerShell CLIXML 乱码——Windows cmd.exe 调用 PowerShell 脚本时输出会包裹在 #&lt; CLIXML ... 标签中。
    /// 检测并移除 CLIXML 块，保留纯文本内容。
    /// </summary>
    private static string FilterCliXml(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return text ?? string.Empty;

        // 检测 CLIXML 起始标记
        var clixmlStart = text.IndexOf("#< CLIXML", StringComparison.Ordinal);
        if (clixmlStart < 0)
            return text;

        // 移除 CLIXML 块：从 #< CLIXML 到最后一个 </Objs> 之后
        var clixmlEnd = text.LastIndexOf("</Objs>", StringComparison.Ordinal);
        if (clixmlEnd < 0)
            return text; // 未闭合，保留原样

        var clixmlEndIndex = clixmlEnd + "</Objs>".Length;
        var before = clixmlStart > 0 ? text[..clixmlStart] : string.Empty;
        var after = clixmlEndIndex < text.Length ? text[clixmlEndIndex..] : string.Empty;
        var result = (before + after).Trim();

        // 递归处理（可能有多段 CLIXML）
        return result.Contains("#< CLIXML", StringComparison.Ordinal)
            ? FilterCliXml(result)
            : result;
    }

    private static string TruncateString(string text, int maxChars)
    {
        if (text.Length <= maxChars) return text;
        return text[..(maxChars - 3)] + "…";
    }

    internal static int CountOccurrences(string text, string sub)
    {
        if (string.IsNullOrEmpty(sub)) return 0;
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(sub, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += sub.Length;
        }
        return count;
    }

    /// <summary>检测字符串的行尾风格。含 \r\n 返回 CRLF，否则返回 LF。</summary>
    internal static string DetectLineEnding(string content)
    {
        return content.Contains("\r\n") ? "\r\n" : "\n";
    }

    /// <summary>从文件前 4KB 字节检测行尾风格，不读取全文件。含 \r\n 返回 CRLF，含 \n 返回 LF，都不含默认 LF。</summary>
    internal static string DetectLineEndingFromFile(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buffer = new byte[Math.Min(BinaryCheckBytes, fs.Length)];
            var read = fs.Read(buffer, 0, buffer.Length);
            for (var i = 0; i < read - 1; i++)
            {
                if (buffer[i] == (byte)'\r' && buffer[i + 1] == (byte)'\n')
                    return "\r\n";
            }
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] == (byte)'\n')
                    return "\n";
            }
            return "\n";
        }
        catch
        {
            return "\n";
        }
    }

    /// <summary>将文本归一化到指定行尾风格。先统一所有 \r\n 到 \n，再替换为目标行尾。</summary>
    internal static string NormalizeLineEndings(string text, string lineEnding)
    {
        if (string.IsNullOrEmpty(text)) return text;
        // 先统一到 LF，再转到目标行尾
        var unified = text.Replace("\r\n", "\n");
        if (lineEnding == "\n") return unified;
        return unified.Replace("\n", lineEnding);
    }

    internal static void EnsureParentDirectory(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (dir is not null && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);
    }

    private static long? TryGetFileSize(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return null; }
    }

    /// <summary>
    /// 在单个文件中搜索并收集命中条目。返回 false 表示预算耗尽（剩余 &lt; 100），调用方应立即停止收集。
    /// </summary>
    private static bool SearchInFile(string filePath, string query, Regex? regex, string basePath, List<SearchHit> results, ref int budgetRemaining, CancellationToken ct)
    {
        try
        {
            var lines = File.ReadAllLines(filePath);
            var relativePath = Path.GetRelativePath(basePath, filePath).Replace('\\', '/');

            for (var i = 0; i < lines.Length && results.Count < MaxSearchContentMatches; i++)
            {
                // 每 256 行检查一次取消请求（避免高频检查开销）
                if ((i & 0xFF) == 0 && ct.IsCancellationRequested)
                    return true;

                // 定位行内第一个命中位置作为窗口中心（正则：行内首个匹配点；普通：OrdinalIgnoreCase 定位）
                int hitCol;
                if (regex is not null)
                {
                    var m = regex.Match(lines[i]);
                    if (!m.Success) continue;
                    hitCol = m.Index;
                }
                else
                {
                    hitCol = lines[i].IndexOf(query, StringComparison.OrdinalIgnoreCase);
                    if (hitCol < 0) continue;
                }

                // 文本窗口：以命中位置为中心，左右交替逐字符扩展（行边界 = 命中行 ± 2 行）
                var window = BuildMatchWindow(lines, i, hitCol, MaxSearchWindowChars);

                // 条目组装：file:line: 窗口，必要时压缩窗口/省略路径，保证总长 ≤ 100 字符
                var (entry, finalWindow, finalPath) = BuildEntryWithCompression(relativePath, i + 1, window);
                results.Add(new SearchHit(finalPath, i + 1, finalWindow, new List<string>(), new List<string>()));

                // 预算累计：file + ':' + lineNumber + ': ' + 文本窗口 的字符数
                budgetRemaining -= entry.Length;
                if (budgetRemaining < SearchBudgetStopRemaining)
                    return false;
            }
            return true;
        }
        catch
        {
            // 跳过无法读取的文件
            return true;
        }
    }

    /// <summary>
    /// 以命中位置为中心构建文本窗口：在"命中行 ± ContextBeforeAfterLines 行"的行边界内，
    /// 从命中位置开始贪婪地向左右交替逐字符扩展，文本（跨行保留换行符，多行展示）累计最多 maxChars 字符。
    /// </summary>
    private static string BuildMatchWindow(string[] lines, int hitLineIdx, int hitCol, int maxChars)
    {
        var firstLine = Math.Max(0, hitLineIdx - ContextBeforeAfterLines);
        var lastLine = Math.Min(lines.Length - 1, hitLineIdx + ContextBeforeAfterLines);

        // 拼接行边界内文本（行间保留换行符），并计算命中位置在拼接文本中的偏移
        var sb = new StringBuilder();
        var center = hitCol;
        for (var i = firstLine; i < hitLineIdx; i++)
            center += lines[i].Length + 1; // 行内容 + 换行符
        sb.Append(lines[firstLine]);
        for (var i = firstLine + 1; i <= lastLine; i++)
        {
            sb.Append('\n');
            sb.Append(lines[i]);
        }
        var text = sb.ToString();
        if (center >= text.Length)
            center = text.Length > 0 ? text.Length - 1 : 0;

        // 左右交替逐字符扩展（先左后右）
        var left = center;
        var right = center;
        var len = 1;
        var goLeft = true;
        while (len < maxChars)
        {
            if (goLeft)
            {
                if (left > 0) { left--; len++; }
                else if (right + 1 < text.Length) { right++; len++; }
                else break;
            }
            else
            {
                if (right + 1 < text.Length) { right++; len++; }
                else if (left > 0) { left--; len++; }
                else break;
            }
            goLeft = !goLeft;
        }
        return text.Substring(left, right - left + 1);
    }

    /// <summary>
    /// 组装单条条目 file:lineNumber: 窗口，保证总长 ≤ MaxSearchEntryChars（100）。
    /// 超长时优先压缩文本窗口（不低于 MinSearchWindowChars）；元信息+最小窗口仍超长（路径极长）时，
    /// 对 file 路径做左侧省略（保留文件名和最近目录段，用 … 占位）。
    /// </summary>
    private static (string Entry, string Window, string FilePath) BuildEntryWithCompression(
        string relativePath, int lineNumber, string window)
    {
        var meta = $"{relativePath}:{lineNumber}: ";
        var entry = meta + window;
        if (entry.Length <= MaxSearchEntryChars)
            return (entry, window, relativePath);

        // 第一步：压缩文本窗口（不低于 MinSearchWindowChars）
        var windowMax = MaxSearchEntryChars - meta.Length;
        if (windowMax >= MinSearchWindowChars)
        {
            window = TrimWindowKeepCenter(window, windowMax);
            entry = meta + window;
            return (entry, window, relativePath);
        }

        // 第二步：路径极长，对 file 左侧省略（保留文件名和最近目录段）
        var lineDigits = lineNumber.ToString().Length;
        var fileMax = MaxSearchEntryChars - MinSearchWindowChars - lineDigits - 3; // ':' + ':' + ": "
        relativePath = ShortenPathLeft(relativePath, fileMax);
        meta = $"{relativePath}:{lineNumber}: ";
        window = TrimWindowKeepCenter(window, Math.Max(0, MaxSearchEntryChars - meta.Length));
        entry = meta + window;
        return (entry, window, relativePath);
    }

    /// <summary>
    /// 对相对路径做左侧省略：优先保留"文件名+最近目录段"（…/dir/file），仍过长则仅保留文件名（…/file），
    /// 保证结果 ≤ maxLen 字符。
    /// </summary>
    private static string ShortenPathLeft(string relativePath, int maxLen)
    {
        if (relativePath.Length <= maxLen)
            return relativePath;

        var segments = relativePath.Split('/');
        if (segments.Length >= 2)
        {
            var dirFile = "…/" + segments[^2] + "/" + segments[^1];
            if (dirFile.Length <= maxLen)
                return dirFile;
        }

        var nameOnly = "…/" + segments[^1];
        if (nameOnly.Length <= maxLen)
            return nameOnly;

        // 文件名仍超长：截断文件名（保留尾部）
        var keep = Math.Max(0, maxLen - "…/".Length);
        return "…/" + segments[^1][^Math.Min(keep, segments[^1].Length)..];
    }

    /// <summary>截断窗口文本到 maxLen，保留中间部分（命中位置大致居中）。</summary>
    private static string TrimWindowKeepCenter(string window, int maxLen)
    {
        if (window.Length <= maxLen) return window;
        var start = (window.Length - maxLen) / 2;
        return window.Substring(start, maxLen);
    }

    private sealed record SearchHit(string RelativePath, int LineNumber, string MatchLine, List<string> Before, List<string> After);
}
#endif
