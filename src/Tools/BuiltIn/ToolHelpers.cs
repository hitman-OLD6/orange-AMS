using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;

using Orange.Ams.Modules;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 内置工具共享辅助静态类（源自旧 BasicTools，2026-08-09 工具包拆分时提取）。
/// 提供路径解析、工作区边界校验、受保护目录、文件读写、行尾检测、CLIXML 过滤等共享能力。
/// 不持有状态，所有运行时信息从调用方传入。
/// </summary>
internal static class ToolHelpers
{
    // ── 安全阈值（沿用旧项目常量） ──
    public const int DefaultWindowLines = 120;
    public const int MaxWindowLines = 500;
    public const int MaxLineChars = 4000;
    public const int MaxSearchContentMatches = 50;
    public const int MaxSearchFileResults = 200;
    public const int MaxListDirectoryEntries = 100;
    public const int MaxStdoutChars = 20000;
    public const int MaxStderrChars = 10000;
    public const int DefaultShellTimeoutSec = 60;
    public const int MaxShellTimeoutSec = 300;
    public const int ContextBeforeAfterLines = 2;
    public const int BinaryCheckBytes = 4096;

    // ── Windows OEM 代码页 P/Invoke ──
    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    /// <summary>获取系统 OEM 编码（Windows 上为 OEM 代码页如 GBK=936，其他平台回退 UTF-8）。</summary>
    public static Encoding GetOemEncoding()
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
    public static string SmartDecode(byte[] bytes)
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
    public static async Task<byte[]> ReadAllBytesAsync(Stream stream, CancellationToken ct)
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
    public const int MaxSearchContentFilesScanned = 2000;   // 最多扫描文件数
    public const int MaxSearchContentTimeSec = 30;           // 工具内时间预算（秒）
    public const long MaxSearchContentFileSize = 1 * 1024 * 1024; // 1 MB，跳过更大文件
    public const int MaxSearchDepth = 10;                    // 搜索最大递归深度
    public const int MaxListDirDepth = 3;                    // ListDirectory 最大递归深度

    // ── SearchContent 预算模式 ──
    public const int MaxSearchBudgetChars = 3000;        // 返回内容总预算（字符）
    public const int MaxSearchEntryChars = 100;          // 单条条目上限（file:line: 窗口，含元信息）
    public const int MaxSearchWindowChars = 50;          // 文本窗口上限（字符）
    public const int MinSearchWindowChars = 20;          // 压缩后文本窗口下限（字符）
    public const int SearchBudgetStopRemaining = 100;    // 剩余预算阈值：剩余 < 100 立即停止收集

    // ── 噪声目录 ──
    public static readonly HashSet<string> IgnoredDirs = new(StringComparer.OrdinalIgnoreCase)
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
    public static readonly HashSet<string> ProtectedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ams"
    };

    /// <summary>.ams 下允许只读的子目录名（OpenFileWindow 可读取）。</summary>
    public static readonly HashSet<string> ReadableSubDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "context"
    };

    /// <summary>.ams 下允许搜索/列举的子目录名（ListDirectory/SearchContent/SearchFiles 可见）。</summary>
    public static readonly HashSet<string> SearchableSubDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "skills"
    };

    public static string ResolvePath(string workspaceRoot, string path)
    {
        if (Path.IsPathRooted(path))
            return Path.GetFullPath(path);
        return Path.GetFullPath(Path.Combine(workspaceRoot, path));
    }

    public static void RequireInsideWorkspace(string workspaceRoot, string resolvedPath, string originalPath)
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
    public static bool IsInsideWorkspace(string workspaceRoot, string resolvedPath)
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
    public static IEnumerable<string> EnumerateFilesSafe(string root, int maxDepth, CancellationToken ct, string pattern = "*")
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

    public static bool IsBinaryFile(string path, int checkBytes = BinaryCheckBytes)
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

    public static string DetectEncoding(string path)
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

    public static (int totalLines, List<string> lines) ReadLines(string path, int startLine, int lineCount)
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
    public static string ReadAllTextWithShare(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static bool ContainsLineNumberMarkers(string text)
    {
        return Regex.IsMatch(text, @"^\s*L\d+\|", RegexOptions.Multiline);
    }

    public static bool IsInIgnoredDirectory(string entryPath, string basePath)
    {
        var relative = Path.GetRelativePath(basePath, entryPath);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(p => IgnoredDirs.Contains(p));
    }

    /// <summary>检查路径是否在受保护目录内（.ams）。受保护目录对所有通用工具不可访问，includeIgnored 无法绕过。</summary>
    public static bool IsInProtectedDirectory(string entryPath, string basePath)
    {
        var relative = Path.GetRelativePath(basePath, entryPath);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Any(p => ProtectedDirs.Contains(p));
    }

    /// <summary>检查路径是否在不可读的受保护子目录内（.ams/archives/ 或 .ams/tkb/，后者为 TKB 移除后保留的防御性拦截）。.ams/context/ 与 .ams/skills/ 允许只读。</summary>
    public static bool IsInReadProtectedDirectory(string entryPath, string basePath)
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
    public static bool IsInSearchProtectedDirectory(string entryPath, string basePath)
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
    public static void RequireNotProtected(string workspaceRoot, string resolvedPath, string originalPath)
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
    public static bool IsWorkspaceDocFile(string workspaceRoot, string filePath)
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

    // ── 文档区（doc-write 工具专用，主 agent 文档写入）──

    /// <summary>文档写入允许的后缀白名单（大小写不敏感）。</summary>
    public static readonly HashSet<string> DocWriteExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".txt",
    };

    /// <summary>
    /// 判断路径是否落在文档区集合内：`.ams/context/`（递归）、`.ams-docs/`（递归）、
    /// `docs/`（递归）、工作区根目录（仅直属文件）。
    /// </summary>
    public static bool IsInsideDocArea(string workspaceRoot, string resolvedPath)
    {
        var root = Path.GetFullPath(workspaceRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var full = Path.GetFullPath(resolvedPath);

        // 工作区根目录直属文件
        var parentDir = Path.GetDirectoryName(full);
        if (parentDir is not null && string.Equals(
                Path.GetFullPath(parentDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                root, StringComparison.OrdinalIgnoreCase))
            return true;

        // docs/、.ams/context/、.ams-docs/ 递归
        return IsUnderDirectory(full, Path.Combine(root, "docs"))
            || IsUnderDirectory(full, Path.Combine(root, ".ams", "context"))
            || IsUnderDirectory(full, Path.Combine(root, ".ams-docs"));
    }

    /// <summary>判断 full 是否在 dir 内（含 dir 本身）。</summary>
    private static bool IsUnderDirectory(string full, string dir)
    {
        var d = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || string.Equals(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), d, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 校验路径满足文档写入约束：① 后缀 ∈ {.md,.txt} ② 排除工作区四文档 ③ 落在文档区集合。
    /// 不满足抛异常（ArgumentException / UnauthorizedAccessException），由调用方捕获返回错误。
    /// </summary>
    public static void RequireInsideDocArea(string workspaceRoot, string resolvedPath, string originalPath)
    {
        var ext = Path.GetExtension(resolvedPath);
        if (!DocWriteExtensions.Contains(ext))
            throw new ArgumentException($"文档写入仅支持 .md/.txt 后缀: {originalPath}");

        if (IsWorkspaceDocFile(workspaceRoot, resolvedPath))
            throw new UnauthorizedAccessException(
                $"受保护工作区文档: {originalPath}（仅可通过 workspace-doc 工具访问）");

        if (!IsInsideDocArea(workspaceRoot, resolvedPath))
            throw new UnauthorizedAccessException(
                $"路径不在文档区: {originalPath}（仅限 .ams/context/、.ams-docs/、docs/ 及子目录、工作区根目录直属文件）");
    }

    /// <summary>
    /// 过滤 PowerShell CLIXML 乱码——Windows cmd.exe 调用 PowerShell 脚本时输出会包裹在 #&lt; CLIXML ... 标签中。
    /// 检测并移除 CLIXML 块，保留纯文本内容。
    /// </summary>
    public static string FilterCliXml(string? text)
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

    public static string TruncateString(string text, int maxChars)
    {
        if (text.Length <= maxChars) return text;
        return text[..(maxChars - 3)] + "…";
    }

    public static int CountOccurrences(string text, string sub)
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
    public static string DetectLineEnding(string content)
    {
        return content.Contains("\r\n") ? "\r\n" : "\n";
    }

    /// <summary>从文件前 4KB 字节检测行尾风格，不读取全文件。含 \r\n 返回 CRLF，含 \n 返回 LF，都不含默认 LF。</summary>
    public static string DetectLineEndingFromFile(string path)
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
    public static string NormalizeLineEndings(string text, string lineEnding)
    {
        if (string.IsNullOrEmpty(text)) return text;
        // 先统一到 LF，再转到目标行尾
        var unified = text.Replace("\r\n", "\n");
        if (lineEnding == "\n") return unified;
        return unified.Replace("\n", lineEnding);
    }

    public static void EnsureParentDirectory(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (dir is not null && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);
    }

    public static long? TryGetFileSize(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return null; }
    }

    /// <summary>
    /// 在单个文件中搜索并收集命中条目。返回 false 表示预算耗尽（剩余 &lt; 100），调用方应立即停止收集。
    /// </summary>
    public static bool SearchInFile(string filePath, string query, Regex? regex, string basePath, List<SearchHit> results, ref int budgetRemaining, CancellationToken ct)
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
    public static string BuildMatchWindow(string[] lines, int hitLineIdx, int hitCol, int maxChars)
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
    public static (string Entry, string Window, string FilePath) BuildEntryWithCompression(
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
    public static string ShortenPathLeft(string relativePath, int maxLen)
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
    public static string TrimWindowKeepCenter(string window, int maxLen)
    {
        if (window.Length <= maxLen) return window;
        var start = (window.Length - maxLen) / 2;
        return window.Substring(start, maxLen);
    }

    public sealed record SearchHit(string RelativePath, int LineNumber, string MatchLine, List<string> Before, List<string> After);
}
