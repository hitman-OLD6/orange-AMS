using System.Text;

using Orange.Ams.Context;
using Orange.Ams.Editing;
using Orange.Ams.Serialization;

namespace Orange.Ams;

/// <summary>
/// 记忆模块--每记忆一个模块实例（模仿 FileWindowModule 模式）。
/// CreateLogMemory 创建并注册（未提交状态，仅 ContextManagerRole 可见）；CommitMemory 标记已提交（全部可见）。
/// 模块持有记忆引用（memoryId）+ 记忆根目录，Build 时经注入缓存注入日志记忆 + 工作记忆成对内容：
/// 首次 build（缓存为空）或缓存失效标记置位时从磁盘源读取并格式化建立缓存，后续 build 用缓存不再读盘。
/// 用户可经外部可编辑接口编辑缓存（格式化注入文本副本，不回写源）；源（磁盘记忆文件）是权威，失效重建回归源。
/// 跨 role 切换保留，不被对话清理波及；归档持久化引用（memoryId+memoryRoot+title+isCommitted）+ 注入缓存 + 失效标记。
/// </summary>
[ContextContributor(200)]
public sealed class MemoryModule : ModuleBase, IContextContributor, IExternallyEditable, IExternallyDeletable
{
    /// <summary>记忆唯一标识（与磁盘目录/文件名共享）。</summary>
    public string MemoryId { get; private set; }

    /// <summary>记忆根目录（{workspaceRoot}/.ams/memory/），用于动态拉取磁盘文件。</summary>
    public string MemoryRoot { get; private set; }

    /// <summary>记忆标题。</summary>
    public string Title { get; private set; }

    /// <summary>是否已提交（可见性状态转换点）。</summary>
    public bool IsCommitted { get; private set; }

    /// <summary>
    /// 注入缓存正文（格式化后的日志记忆 + 工作记忆注入文本，Build 时注入）。
    /// 首次 build 或失效重建时从记忆源（磁盘 json + md）读取并格式化填充；
    /// 用户可经外部编辑接口修改缓存（不回写源文件）。
    /// </summary>
    public string CachedContent { get; private set; }

    /// <summary>
    /// 缓存失效标记——true 时下次 Build 从记忆源重新读取格式化重建缓存并自动清除。
    /// 除非用户手动标记，缓存不自动重建。持久化，随模块归档。
    /// </summary>
    public bool CacheInvalidated { get; internal set; }

    /// <summary>运行时构造（CreateLogMemory 调用）。</summary>
    public MemoryModule(string memoryId, string memoryRoot, string title)
    {
        MemoryId = memoryId ?? throw new ArgumentNullException(nameof(memoryId));
        MemoryRoot = memoryRoot ?? throw new ArgumentNullException(nameof(memoryRoot));
        Title = title ?? "";
        IsCommitted = false;
        CachedContent = "";
        CacheInvalidated = false;
    }

    /// <summary>读档用无参构造（反射创建空壳）。</summary>
    internal MemoryModule()
    {
        MemoryId = "";
        MemoryRoot = "";
        Title = "";
        IsCommitted = false;
        CachedContent = "";
        CacheInvalidated = false;
    }

    /// <summary>标记已提交（CommitMemory 调用）。</summary>
    public void MarkCommitted() => IsCommitted = true;

    /// <summary>
    /// 构建上下文：经注入缓存注入日志记忆 + 工作记忆成对内容到 document section。
    /// 可见性：已提交→全部可见；未提交→仅 ContextManagerRole 可见。
    /// 缓存为空（首次）或失效标记置位时从磁盘源读取格式化建立缓存，后续用缓存不再读盘。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        // QI6 可见性：已提交→全部可见；未提交→仅上下文管理者可见
        var visible = IsCommitted || Owner?.Role?.RoleId == "ContextManagerRole";
        if (!visible)
            return operations;

        // 注入缓存模式：缓存为空（首次）或失效标记置位时，从记忆源读取格式化建立缓存
        if (string.IsNullOrEmpty(CachedContent) || CacheInvalidated)
        {
            var rebuilt = TryBuildCacheFromSource();
            // 重建成功填充缓存并自动清除标记；失败（源无内容）保留旧缓存并清除标记避免重复尝试
            CacheInvalidated = false;
        }
        if (string.IsNullOrEmpty(CachedContent))
            return operations;

        var buildId = Guid.NewGuid().ToString();
        var fragment = new Fragment(buildId + "#f0", CachedContent);
        var message = new Message(buildId + "#memory", AuthorRole.User, new[] { fragment });
        message.Tags.Add("memory");
        message.Owner = this;
        var entry = new SingleMessageEntry(buildId + "#entry", message);

        operations.Add(new InjectOperation("reference", entry));
        return operations;
    }

    /// <summary>
    /// 从记忆源（磁盘 json + md）读取并格式化填充注入缓存。
    /// 日志记忆 + 工作记忆成对：已提交→工作记忆静态全文；未提交→锚点列表摘要。
    /// 源无内容（文件不存在）时返回 null（保留旧缓存）。
    /// </summary>
    private string? TryBuildCacheFromSource()
    {
        var svc = new MemoryFileService(MemoryRoot);
        var log = svc.ReadLogMemory(MemoryId);
        // QI13：未提交→注入锚点列表摘要（每条概括文本，不含 coveredRecordIds）；
        //       已提交→注入静态全文（ReadWorkMemory 返回的已是静态文本）
        string? work;
        if (IsCommitted)
        {
            work = svc.ReadWorkMemory(MemoryId);
        }
        else
        {
            var anchors = svc.ReadMemoryAnchors(MemoryId);
            work = anchors.Count == 0 ? "（尚无记忆锚点）" : FormatAnchorSummary(anchors);
        }
        if (log is null && work is null)
            return null;

        CachedContent = FormatMemorySection(log, work);
        return CachedContent;
    }

    /// <summary>格式化锚点列表摘要（未提交记忆注入用）：每条 "- {summary}"，不含 coveredRecordIds。</summary>
    private static string FormatAnchorSummary(IReadOnlyList<MemoryAnchorData> anchors)
    {
        var sb = new StringBuilder();
        sb.AppendLine("（记忆锚点列表，共 " + anchors.Count + " 条）");
        foreach (var anchor in anchors)
        {
            sb.AppendLine("- " + (string.IsNullOrWhiteSpace(anchor.Summary) ? "<空摘要>" : anchor.Summary));
        }
        return sb.ToString();
    }

    /// <summary>格式化注入文本：日志记忆（标题+四要素）+ 工作记忆全文。</summary>
    private static string FormatMemorySection(LogMemoryData? log, string? work)
    {
        var sb = new StringBuilder();
        var title = log?.Title ?? "";
        var memoryId = log?.MemoryId ?? "";
        sb.AppendLine($"[Memory memoryId={memoryId} title={title} committed={log is not null}]");
        if (log is not null)
        {
            sb.AppendLine("需求: " + log.Requirement);
            sb.AppendLine("实现: " + log.Implementation);
            sb.AppendLine("过程: " + log.Process);
            sb.AppendLine("结果: " + log.Result);
        }
        if (!string.IsNullOrWhiteSpace(work))
        {
            sb.AppendLine("---工作记忆---");
            sb.AppendLine(work);
        }
        sb.AppendLine("[/Memory]");
        return sb.ToString();
    }

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        // QI5：持久化引用（memoryId/memoryRoot/title/isCommitted）+ 注入缓存 + 失效标记
        writer.Write("memoryId", MemoryId);
        writer.Write("memoryRoot", MemoryRoot);
        writer.Write("title", Title);
        writer.Write("isCommitted", IsCommitted);
        writer.Write("cachedContent", CachedContent);
        writer.Write("cacheInvalidated", CacheInvalidated);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        MemoryId = reader.ReadString("memoryId");
        MemoryRoot = reader.ReadString("memoryRoot");
        Title = reader.ReadString("title");
        IsCommitted = reader.ReadBool("isCommitted");
        // 旧存档无 cachedContent 键 → 缓存为空，下次 build 自动从源建立（无需迁移）
        CachedContent = reader.ReadNullableString("cachedContent") ?? "";
        CacheInvalidated = reader.ReadBool("cacheInvalidated");
    }

    // ===== IExternallyEditable（外部编辑，面向用户）=====

    /// <inheritdoc />
    /// <remarks>暴露 title/CachedContent/CacheInvalidated 可编辑。memoryId/memoryRoot/isCommitted 不入快照（不可编辑）。</remarks>
    public EditSnapshotWriter WriteSnapshot()
    {
        var w = new EditSnapshotWriter();
        w.WriteType("MemoryModule");
        w.Write("title", Title);
        w.Write("cachedContent", CachedContent);
        w.Write("cacheInvalidated", CacheInvalidated);
        return w;
    }

    /// <inheritdoc />
    public void ApplySnapshot(EditSnapshotReader reader)
    {
        Title = reader.Read<string>("title");
        CachedContent = reader.Read<string>("cachedContent");
        CacheInvalidated = reader.Read<bool>("cacheInvalidated");
    }
}
