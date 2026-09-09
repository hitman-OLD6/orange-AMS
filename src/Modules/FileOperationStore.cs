using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;

namespace Orange.Ams.Modules;

/// <summary>
/// file-ops 持久化存储——per-file 文件操作栈（<see cref="FileOperationStack"/>）的磁盘镜像存储（D4/D10/D20）。
/// 镜像布局：{workspaceRoot}/.ams/file-ops/{工作区相对路径}.json（相对路径分隔符统一正斜杠），json 为权威数据源。
/// 设计决策（D26-D37）：
/// - Load 不存在/损坏返回 null（json 权威：不存在即无历史）；GetOrCreateStack = Load ?? 新建空栈（D26）。
/// - 无内存缓存，每次读-改-写锁内全量读盘（D27，多 agent 共享、无跨 agent 失效通知，避免双重真相）。
/// - per-file 锁：ConcurrentDictionary&lt;string, object&gt;，key=规范化绝对路径+OrdinalIgnoreCase，永久持有不清理（D28/D35）。
/// - 原子写：同目录临时文件 + File.Move 覆盖（正常路径不会出现半写文件）；写入前 Trim 双栈至容量上限（D17 滚动清理持久化）。
/// - 路径统一绝对路径输入；workspace 根之外拒绝：Load→null、Save/Delete/Execute→false（D33）。
/// - 损坏 json 容错：Load→null、枚举跳过，不抛异常、不影响其他文件（D32）。
/// - 锁职责内嵌 store：Execute 回调式原子 API，单步方法各自加锁；GetOrCreateLock 为 internal 辅助（D34）。
/// - 同步锁语义：object + C# lock，不引入异步锁（D37）。
/// </summary>
public sealed class FileOperationStore
{
    /// <summary>
    /// 工作区级共享存储实例（按规范化 workspaceRoot 键控，跨 agent 共享同一 per-file 锁字典，S-Q1）。
    /// file-ops 是工作区级持久历史（Q8），多 agent（父子/兄弟委托）并发写同一文件操作记录时必须共享锁保证原子性。
    /// </summary>
    private static readonly ConcurrentDictionary<string, FileOperationStore> _instances = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _workspaceRoot;
    private readonly ConcurrentDictionary<string, object> _locks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>创建 file-ops 持久化存储。</summary>
    /// <param name="workspaceRoot">Workspace 根路径（可注入，测试用临时目录模拟；D38）。镜像写入其下 .ams/file-ops 子目录。</param>
    public FileOperationStore(string workspaceRoot)
    {
        ArgumentNullException.ThrowIfNull(workspaceRoot);
        _workspaceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
    }

    /// <summary>
    /// 获取工作区级共享 FileOperationStore 实例（S-Q1 静态单例）。
    /// 同一 workspaceRoot 返回同一实例——跨 agent 共享 per-file 锁字典，保证并发原子性。
    /// </summary>
    /// <param name="workspaceRoot">Workspace 根路径（规范化比较，区分大小写忽略）。</param>
    public static FileOperationStore GetInstance(string workspaceRoot)
    {
        ArgumentNullException.ThrowIfNull(workspaceRoot);
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
        return _instances.GetOrAdd(normalized, static root => new FileOperationStore(root));
    }

    /// <summary>镜像根目录（{workspaceRoot}/.ams/file-ops）。</summary>
    public string BaseDirectory => Path.Combine(_workspaceRoot, ".ams", "file-ops");

    // ═══════════════════════════════════════════
    //  公共 API：Load / Save / Execute / GetOrCreateStack / Delete / 枚举
    // ═══════════════════════════════════════════

    /// <summary>
    /// 读取文件操作栈（per-file 锁内全量读盘，D27）。
    /// json 不存在 → null；json 损坏 → null（D32，视同无历史）；workspace 外路径 → null（D33）。不抛异常。
    /// </summary>
    public FileOperationStack? Load(string filePath)
    {
        var fullPath = ResolveAndValidate(filePath);
        if (fullPath is null)
        {
            return null;
        }

        lock (GetOrCreateLock(fullPath))
        {
            return LoadCore(fullPath);
        }
    }

    /// <summary>
    /// 原子保存操作栈：写入前 Trim 双栈至各 <see cref="FileOperationStack.MaxStackSize"/> 条（D17 滚动清理持久化），
    /// 同目录临时文件 + File.Move 覆盖（原子替换，正常路径不产生半写文件）。
    /// 返回 false：workspace 外路径（不落盘，D33）或 IO 失败（不抛异常）。
    /// 注意：本方法会就地裁剪 <paramref name="stack"/> 的 undo/redo 栈至容量上限。
    /// </summary>
    public bool Save(FileOperationStack stack)
    {
        ArgumentNullException.ThrowIfNull(stack);
        var fullPath = ResolveAndValidate(stack.FilePath);
        if (fullPath is null)
        {
            return false;
        }

        lock (GetOrCreateLock(fullPath))
        {
            return SaveCore(stack, fullPath);
        }
    }

    /// <summary>
    /// 读-改-写原子提交（D34）：per-file 锁内 Load（无记录则新建空栈）→ <paramref name="mutate"/> 修改栈 → Save 落盘。
    /// 原子性由 store 保证，调用方无需（也无法）绕过锁。
    /// 返回 false：workspace 外路径（mutate 不被调用、不落盘）。mutate 内部抛异常会向外传播且不落盘。
    /// </summary>
    public bool Execute(string filePath, Action<FileOperationStack> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        var fullPath = ResolveAndValidate(filePath);
        if (fullPath is null)
        {
            return false;
        }

        lock (GetOrCreateLock(fullPath))
        {
            var stack = LoadCore(fullPath) ?? new FileOperationStack(fullPath);
            mutate(stack);
            return SaveCore(stack, fullPath);
        }
    }

    /// <summary>
    /// 获取文件操作栈（Load ?? 新建空栈，D26 写路径封装）。不落盘——仅显式 Save/Execute 才生成镜像（D4 首次编辑才生成）。
    /// workspace 外路径返回无法落盘的空栈（后续 Save 返回 false）。
    /// </summary>
    public FileOperationStack GetOrCreateStack(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        var fullPath = ResolveAndValidate(filePath);
        if (fullPath is null)
        {
            try
            {
                fullPath = Path.GetFullPath(filePath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                fullPath = filePath;
            }
        }

        lock (GetOrCreateLock(fullPath))
        {
            return LoadCore(fullPath) ?? new FileOperationStack(fullPath);
        }
    }

    /// <summary>
    /// 删除指定文件的操作记录（D19/D29）：锁内删除镜像 json（与并发 Save 天然串行，D35），
    /// 成功后 best effort 递归向上清理变空的镜像目录（遇非空停止）。
    /// 返回 true=已删除；false=记录不存在或 workspace 外路径。锁对象保留不清理（D28）。
    /// </summary>
    public bool Delete(string filePath)
    {
        var fullPath = ResolveAndValidate(filePath);
        if (fullPath is null)
        {
            return false;
        }

        lock (GetOrCreateLock(fullPath))
        {
            var mirror = ResolveMirrorPath(fullPath);
            if (!File.Exists(mirror))
            {
                return false;
            }

            try
            {
                File.Delete(mirror);
                CleanupEmptyDirs(Path.GetDirectoryName(mirror)!);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return false;
            }
        }
    }

    /// <summary>列出 file-ops 下全部有操作记录的文件绝对路径（轻量枚举，不反序列化；D30）。</summary>
    public IEnumerable<string> EnumeratePaths()
    {
        if (!Directory.Exists(BaseDirectory))
        {
            return Array.Empty<string>();
        }

        var paths = new List<string>();
        foreach (var mirror in Directory.EnumerateFiles(BaseDirectory, "*.json", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(BaseDirectory, mirror);
            var noExt = relative.EndsWith(".json", StringComparison.Ordinal) ? relative[..^5] : relative;
            paths.Add(Path.Combine(_workspaceRoot, noExt.Replace('/', Path.DirectorySeparatorChar)));
        }

        return paths;
    }

    /// <summary>枚举全部操作栈（全量反序列化；损坏文件跳过不中断，D30/D32）。按 AgentId/DelegationId 过滤由上层完成（D31）。</summary>
    public IEnumerable<FileOperationStack> EnumerateAll()
    {
        var stacks = new List<FileOperationStack>();
        foreach (var path in EnumeratePaths())
        {
            var stack = Load(path);
            if (stack is not null)
            {
                stacks.Add(stack);
            }
        }

        return stacks;
    }

    /// <summary>
    /// 是否存在任何文件的 redo 记录（S10，可见性门控用：有 redo 才暴露 Redo 工具）。
    /// 全量反序列化枚举；损坏文件跳过不中断（D32）；无记录直接 false。
    /// </summary>
    public bool HasAnyRedo()
    {
        foreach (var stack in EnumerateAll())
        {
            if (stack.RedoStack.Count > 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>获取文件 per-file 锁对象（D37：object + C# lock 同步语义）。internal：原子性由 store API 保证，调用方不直接持锁（D34）。</summary>
    internal object GetOrCreateLock(string filePath)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        var fullPath = Path.GetFullPath(filePath);
        return _locks.GetOrAdd(fullPath, static _ => new object());
    }

    // ═══════════════════════════════════════════
    //  内部：路径映射 / 锁内 Core / 序列化恢复
    // ═══════════════════════════════════════════

    /// <summary>规范化绝对路径并校验位于 workspace 根之下；空/非法/越界返回 null（D33 防御路径穿越）。</summary>
    private string? ResolveAndValidate(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(filePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        var relative = Path.GetRelativePath(_workspaceRoot, fullPath);
        if (relative == "." || Path.IsPathRooted(relative)
            || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return null;
        }

        return fullPath;
    }

    /// <summary>镜像文件路径：{BaseDirectory}/{相对路径(正斜杠)}.json（D4/D9/D10：相对路径分隔符统一正斜杠）。</summary>
    private string ResolveMirrorPath(string fullPath)
    {
        var relative = Path.GetRelativePath(_workspaceRoot, fullPath);
        return Path.Combine(BaseDirectory, relative.Replace(Path.DirectorySeparatorChar, '/') + ".json");
    }

    private FileOperationStack? LoadCore(string fullPath)
    {
        var mirror = ResolveMirrorPath(fullPath);
        if (!File.Exists(mirror))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(mirror);
            var dto = JsonSerializer.Deserialize<FileOperationStackDto>(json, FileOperationJson.DefaultOptions);
            if (dto is null) return null;
            // 路径重定位：镜像 json 内 DTO.FilePath 可能是旧工作区绝对路径（工作区移动后）。
            // 若 DTO.FilePath 不在当前工作区内，回退用调用方当前解析的 fullPath（路径边界裁定 2026-08-09 QI9-a）。
            if (!string.IsNullOrEmpty(dto.FilePath) && ResolveAndValidate(dto.FilePath) is null)
                dto.FilePath = fullPath;
            return Restore(dto, fullPath);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null; // D32：损坏 json 视同无历史，不抛异常、不影响其他文件
        }
    }

    private bool SaveCore(FileOperationStack stack, string fullPath)
    {
        string? tmp = null;
        try
        {
            stack.Trim(); // D17 滚动清理持久化：写入前裁剪双栈至各 MaxStackSize 条
            var mirror = ResolveMirrorPath(fullPath);
            var dir = Path.GetDirectoryName(mirror)!;
            Directory.CreateDirectory(dir);
            var dto = FileOperationStackDto.From(stack, fullPath);
            var json = JsonSerializer.Serialize(dto, FileOperationJson.DefaultOptions);
            tmp = Path.Combine(dir, Path.GetFileName(mirror) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllText(tmp, json);
            File.Move(tmp, mirror, overwrite: true);
            tmp = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
        finally
        {
            if (tmp is not null)
            {
                try
                {
                    File.Delete(tmp);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }

    /// <summary>best effort 递归向上清理变空的镜像目录，遇到非空目录或到达镜像根目录停止（D29）。</summary>
    private void CleanupEmptyDirs(string dir)
    {
        try
        {
            var stop = BaseDirectory;
            while (!string.Equals(dir, stop, StringComparison.OrdinalIgnoreCase)
                   && dir.StartsWith(stop, StringComparison.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(dir) || Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    break;
                }

                Directory.Delete(dir);
                var parent = Path.GetDirectoryName(dir);
                if (parent is null)
                {
                    break;
                }

                dir = parent;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort：目录清理失败不影响删除语义（D29）
        }
    }

    /// <summary>
    /// 从持久化 DTO 恢复栈实例。FileOperationStack 的 _undoOps/_redoOps 为 private readonly 且无公开恢复入口
    /// （Push 会重算 LastKnownState 且依赖未持久化的初始状态），故反射填充私有字段恢复完整状态。
    /// 仅 instance 字段（.NET 运行时允许反射写入 instance readonly，static readonly 才受限）。
    /// </summary>
    private static FileOperationStack Restore(FileOperationStackDto dto, string fallbackPath)
    {
        var stack = new FileOperationStack(string.IsNullOrEmpty(dto.FilePath) ? fallbackPath : dto.FilePath, dto.LastKnownState);
        typeof(FileOperationStack).GetField("_undoOps", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(stack, dto.Undo ?? new List<FileOperation>());
        typeof(FileOperationStack).GetField("_redoOps", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(stack, dto.Redo ?? new List<FileOperation>());
        return stack;
    }
}

/// <summary>
/// <see cref="FileOperationStack"/> 的持久化形状（json 为权威数据源，D20）。
/// 字段命名沿用 FileOperationJson.DefaultOptions（camelCase）：filePath / lastKnownState / undo / redo。
/// </summary>
internal sealed class FileOperationStackDto
{
    public string FilePath { get; set; } = "";

    public string? LastKnownState { get; set; }

    public List<FileOperation> Undo { get; set; } = new();

    public List<FileOperation> Redo { get; set; } = new();

    public static FileOperationStackDto From(FileOperationStack stack, string normalizedFullPath) => new()
    {
        FilePath = normalizedFullPath,
        LastKnownState = stack.LastKnownState,
        Undo = stack.UndoStack.ToList(),
        Redo = stack.RedoStack.ToList(),
    };
}
