using Orange.Ams.Context;
using Orange.Ams.Serialization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orange.Ams;

/// <summary>
/// 文档管理模块--grill 模式下所有 grill agent 持有的普通模块 + IContextContributor。
/// 管理需求/实现文档的文件系统存储与注册表，注入文档位置提示（而非全文）。
/// 主 agent 持有"管理"职责（根目录创建、注册表维护），子 agent/临时父持有"注入"职责（位置提示）。
/// 替代原 KBConnectorModule + TaskKBStore + TaskKBRefModule（2026-07-27 重构）。
/// </summary>
[ContextContributor(140)]
public sealed class DocManagerModule : ModuleBase, IContextContributor
{
    /// <summary>agent 的文档目录绝对路径（如 `{workspaceRoot}/.ams-docs/{agentId}/`）。</summary>
    public string DocRootPath { get; private set; } = string.Empty;

    /// <summary>.ams-docs 根目录绝对路径（注册表所在目录）。</summary>
    public string DocsRoot { get; private set; } = string.Empty;

    /// <summary>是否为主 agent（主 agent 负责根目录创建+注册表初始化）。</summary>
    internal bool IsMainAgent { get; private set; }

    /// <summary>注册表 markdown 路径。</summary>
    private string RegistryMdPath => Path.Combine(DocsRoot, "registry.md");

    /// <summary>注册表 JSON 路径。</summary>
    private string RegistryJsonPath => Path.Combine(DocsRoot, "registry.json");

    /// <summary>需求文档文件名（固定）。</summary>
    private const string DocFileName = "需求文档.md";

    /// <summary>运行时构造（工厂方法使用）。</summary>
    private DocManagerModule(string docRootPath, string docsRoot, bool isMainAgent)
    {
        DocRootPath = docRootPath;
        DocsRoot = docsRoot;
        IsMainAgent = isMainAgent;
    }

    /// <summary>读档用无参构造。</summary>
    internal DocManagerModule() { }

    // ═══════════════════════════════════════════
    //  工厂方法
    // ═══════════════════════════════════════════

    /// <summary>
    /// 为主 agent 创建 DocManagerModule。
    /// 创建 .ams-docs 根目录 + agent 目录 + 空注册表。
    /// </summary>
    public static DocManagerModule CreateForMainAgent(string workspaceRoot, string agentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);

        var docsRoot = Path.Combine(workspaceRoot, ".ams-docs");
        var docRootPath = Path.Combine(docsRoot, agentId);

        Directory.CreateDirectory(docsRoot);
        Directory.CreateDirectory(docRootPath);

        var module = new DocManagerModule(docRootPath, docsRoot, isMainAgent: true);

        // 初始化注册表（如不存在）
        if (!File.Exists(module.RegistryJsonPath))
        {
            WriteAllTextWithRetry(module.RegistryJsonPath, "[]");
        }
        if (!File.Exists(module.RegistryMdPath))
        {
            module.WriteRegistryMd(new List<RegistryEntry>());
        }

        return module;
    }

    /// <summary>
    /// 为子 agent 创建 DocManagerModule。
    /// 在父 agent 目录下创建子目录 + 空白需求文档 + 注册到注册表。
    /// </summary>
    public static DocManagerModule CreateForChildAgent(DocManagerModule parentDocManager, string childAgentId)
    {
        ArgumentNullException.ThrowIfNull(parentDocManager);
        ArgumentException.ThrowIfNullOrWhiteSpace(childAgentId);

        var docRootPath = Path.Combine(parentDocManager.DocRootPath, childAgentId);
        var docsRoot = parentDocManager.DocsRoot;

        Directory.CreateDirectory(docRootPath);

        // 创建空白需求文档
        var docPath = Path.Combine(docRootPath, DocFileName);
        if (!File.Exists(docPath))
        {
            WriteAllTextWithRetry(docPath, "# 待定\n");
        }

        // 从父 DocRootPath 提取父 agent ID
        var parentAgentId = new DirectoryInfo(parentDocManager.DocRootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)).Name;

        var module = new DocManagerModule(docRootPath, docsRoot, isMainAgent: false);

        // 注册到注册表
        var workspaceRoot = Path.GetDirectoryName(docsRoot)!;
        var relativeDocPath = Path.GetRelativePath(workspaceRoot, docPath);
        module.AddToRegistry(childAgentId, "待定", relativeDocPath, parentAgentId);

        return module;
    }

    /// <summary>
    /// 为临时父创建 DocManagerModule。
    /// 注入子的文档路径（临时父编辑子的文档，路径相同）。
    /// </summary>
    public static DocManagerModule CreateForTempParent(DocManagerModule childDocManager)
    {
        ArgumentNullException.ThrowIfNull(childDocManager);
        return new DocManagerModule(childDocManager.DocRootPath, childDocManager.DocsRoot, isMainAgent: false);
    }

    // ═══════════════════════════════════════════
    //  内部 API
    // ═══════════════════════════════════════════

    /// <summary>获取 agent 的需求文档路径（动态查找目录中的 .md 文件）。</summary>
    public string GetDocumentPath(string agentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        return FindDocInDir(DocRootPath) ?? Path.Combine(DocRootPath, DocFileName);
    }

    /// <summary>检查文档是否存在且内容非空。</summary>
    public bool IsDocumentNonEmpty(string agentId)
    {
        var path = FindDocInDir(DocRootPath);
        if (path is null)
            return false;
        var content = ReadAllTextWithRetry(path);
        return !string.IsNullOrWhiteSpace(content);
    }

    /// <summary>获取子 agent 文档路径列表（遍历 DocRootPath 下的子目录，动态查找 .md 文件）。</summary>
    public IReadOnlyList<string> GetChildDocPaths(string agentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agentId);
        var result = new List<string>();
        if (!Directory.Exists(DocRootPath))
            return result;

        foreach (var dir in Directory.GetDirectories(DocRootPath))
        {
            var docPath = FindDocInDir(dir);
            if (docPath is not null)
                result.Add(docPath);
        }
        return result;
    }

    // ═══════════════════════════════════════════
    //  IContextContributor
    // ═══════════════════════════════════════════

    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        if (Owner is null)
            return operations;

        var workspaceRoot = Owner.Config?.WorkspaceRoot;
        if (string.IsNullOrEmpty(workspaceRoot))
            return operations;

        // 查找自身目录中的 .md 文件（Build 和标题同步共用一次扫描）
        var ownDocPath = FindDocInDir(DocRootPath);

        // 标题惰性同步
        SyncTitleFromDocument(ownDocPath);

        // 计算相对路径并统一为正斜杠（LLM 友好，避免 JSON 转义问题）
        var relativeDocDir = ToForwardSlash(Path.GetRelativePath(workspaceRoot, DocRootPath));
        var relativeRegistryPath = ToForwardSlash(Path.GetRelativePath(workspaceRoot, RegistryMdPath));
        var relativeOwnDoc = ownDocPath is not null
            ? ToForwardSlash(Path.GetRelativePath(workspaceRoot, ownDocPath))
            : null;

        // 获取子 agent 文档目录列表（带标题，便于 agent 按需读取）
        var registry = ReadRegistryJson();
        var childDirs = new List<string>();
        if (Directory.Exists(DocRootPath))
        {
            foreach (var dir in Directory.GetDirectories(DocRootPath))
            {
                var childDoc = FindDocInDir(dir);
                if (childDoc is not null)
                {
                    var childAgentId = new DirectoryInfo(dir).Name;
                    var relativeChildPath = ToForwardSlash(Path.GetRelativePath(workspaceRoot, childDoc));
                    // 从注册表查找标题
                    var title = registry.Find(e => e.AgentId == childAgentId)?.Title ?? "(未注册)";
                    childDirs.Add($"- **{title}** `{childAgentId}`: {relativeChildPath}");
                }
            }
        }

        // 从注册表查找自身标题
        var ownAgentId = new DirectoryInfo(DocRootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)).Name;
        var ownTitle = registry.Find(e => e.AgentId == ownAgentId)?.Title;

        var sb = new StringBuilder();
        sb.AppendLine("## 文档位置提示");
        sb.AppendLine();
        if (relativeOwnDoc is not null)
        {
            var titleStr = ownTitle is not null && ownTitle != "待定"
                ? $"（{ownTitle}）"
                : "";
            sb.AppendLine($"你的需求文档{titleStr}路径：`{relativeOwnDoc}`");
        }
        sb.AppendLine($"你的文档目录：`{relativeDocDir}`");
        sb.AppendLine();
        sb.AppendLine("### 操作指引");
        sb.AppendLine("- 使用 `OpenFileWindow` 读取需求文档（路径见上方）");
        sb.AppendLine("- 使用 `WriteFile` 创建或全量重写文档");
        sb.AppendLine("- 使用 `ReplaceInFile` 修改文档中已有的文本");
        sb.AppendLine("- 文档格式：首行为 `# 标题`，标题会自动同步到注册表");
        sb.AppendLine("- **不要搜索文件--路径已在上方给出，直接用 OpenFileWindow 打开即可**");
        sb.AppendLine();

        if (childDirs.Count > 0)
        {
            sb.AppendLine("### 子 agent 文档（实现文档视角）");
            sb.AppendLine("以下是你委托的子 agent 的需求文档（= 你的实现文档）。按标题判断是否需要读取：");
            foreach (var child in childDirs)
                sb.AppendLine(child);
            sb.AppendLine();
        }

        sb.AppendLine("### 注册表");
        sb.AppendLine($"全局文档概览（除非有必要才查看）：`{relativeRegistryPath}`");

        var fragmentId = Guid.NewGuid().ToString();
        var fragment = new Fragment(fragmentId, sb.ToString());
        var message = new Message(fragmentId + "#doc-location", AuthorRole.System, new[] { fragment });
        message.Tags.Add("doc-location");
        var entry = new SingleMessageEntry(fragmentId + "#doc-location-entry", message);
        operations.Add(new InjectOperation("doc-location", entry));

        return operations;
    }

    /// <summary>将路径分隔符统一为正斜杠（LLM 友好，避免 JSON 反斜杠转义问题）。</summary>
    private static string ToForwardSlash(string path) => path.Replace('\\', '/');

    /// <summary>
    /// 在目录中查找 .md 文档文件。跳过 registry.md，返回第一个匹配。
    /// 文件名可能变化，不硬编码固定文件名。
    /// </summary>
    private static string? FindDocInDir(string dirPath)
    {
        if (!Directory.Exists(dirPath))
            return null;

        foreach (var file in Directory.GetFiles(dirPath, "*.md"))
        {
            var name = Path.GetFileName(file);
            if (string.Equals(name, "registry.md", StringComparison.OrdinalIgnoreCase))
                continue;
            return file;
        }
        return null;
    }

    // ═══════════════════════════════════════════
    //  注册表管理
    // ═══════════════════════════════════════════

    /// <summary>注册表条目。</summary>
    internal sealed record RegistryEntry(
        [property: JsonPropertyName("agentId")] string AgentId,
        [property: JsonPropertyName("title")] string Title,
        [property: JsonPropertyName("docPath")] string DocPath,
        [property: JsonPropertyName("parentAgentId")] string? ParentAgentId);

    /// <summary>读取 JSON 注册表。</summary>
    private List<RegistryEntry> ReadRegistryJson()
    {
        if (!File.Exists(RegistryJsonPath))
            return new List<RegistryEntry>();
        var json = ReadAllTextWithRetry(RegistryJsonPath);
        return JsonSerializer.Deserialize<List<RegistryEntry>>(json) ?? new List<RegistryEntry>();
    }

    /// <summary>写入 JSON + Markdown 注册表。</summary>
    private void WriteRegistry(List<RegistryEntry> entries)
    {
        WriteRegistryJson(entries);
        WriteRegistryMd(entries);
    }

    /// <summary>写入 JSON 注册表（原子写入：临时文件 + Move）。</summary>
    private void WriteRegistryJson(List<RegistryEntry> entries)
    {
        var json = JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true });
        WriteAllTextWithRetry(RegistryJsonPath, json);
    }

    /// <summary>写入 Markdown 注册表（原子写入：临时文件 + Move）。</summary>
    private void WriteRegistryMd(List<RegistryEntry> entries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# 需求/实现文档注册表");
        sb.AppendLine();
        sb.AppendLine("| Agent ID | 标题 | 文档路径 | 父 Agent ID |");
        sb.AppendLine("|----------|------|----------|-------------|");
        foreach (var e in entries)
        {
            sb.AppendLine($"| {e.AgentId} | {e.Title} | {e.DocPath} | {e.ParentAgentId ?? "-"} |");
        }
        WriteAllTextWithRetry(RegistryMdPath, sb.ToString());
    }

    /// <summary>添加条目到注册表（JSON + Markdown 同步）。</summary>
    private void AddToRegistry(string agentId, string title, string docPath, string? parentAgentId)
    {
        var entries = ReadRegistryJson();
        // 移除同 agentId 的旧条目（幂等）
        entries.RemoveAll(e => e.AgentId == agentId);
        entries.Add(new RegistryEntry(agentId, title, docPath, parentAgentId));
        WriteRegistry(entries);
    }

    /// <summary>更新注册表中条目的标题（JSON + Markdown 同步）。</summary>
    private void UpdateRegistryTitle(string agentId, string title)
    {
        var entries = ReadRegistryJson();
        var idx = entries.FindIndex(e => e.AgentId == agentId);
        if (idx >= 0)
        {
            if (entries[idx].Title == title)
                return; // 无变化
            entries[idx] = entries[idx] with { Title = title };
            WriteRegistry(entries);
        }
    }

    /// <summary>从文档首行提取标题并惰性同步到注册表。</summary>
    private void SyncTitleFromDocument(string? docPath)
    {
        if (docPath is null)
            return;

        var agentId = new DirectoryInfo(DocRootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)).Name;

        try
        {
            string? firstLine = null;
            using (var fs = new FileStream(docPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fs, Encoding.UTF8))
            {
                firstLine = reader.ReadLine();
            }

            if (firstLine is null)
                return;

            // 提取 `# 标题` 中的标题
            string title;
            if (firstLine.StartsWith("# "))
                title = firstLine[2..].Trim();
            else
                title = firstLine.Trim();

            if (string.IsNullOrEmpty(title))
                return;

            UpdateRegistryTitle(agentId, title);
        }
        catch
        {
            // 文件读取失败不阻塞 Build()
        }
    }

    // ═══════════════════════════════════════════
    //  归档
    // ═══════════════════════════════════════════

    protected override void WriteArchive(ArchiveWriter writer)
    {
        writer.Write("docRootPath", DocRootPath);
        writer.Write("docsRoot", DocsRoot);
        writer.Write("isMainAgent", IsMainAgent);
    }

    protected override void ReadArchive(ArchiveReader reader)
    {
        DocRootPath = reader.ReadString("docRootPath");
        DocsRoot = reader.ReadString("docsRoot");
        IsMainAgent = reader.ReadBool("isMainAgent");
    }

    // ═══════════════════════════════════════════
    //  并发安全文件 I/O（FileShare.ReadWrite + 重试 + 原子写入）
    // ═══════════════════════════════════════════

    /// <summary>并发安全读取文件全文（FileShare.ReadWrite + 重试）。</summary>
    private static string ReadAllTextWithRetry(string path, int maxRetries = 5)
    {
        for (var i = 0; i < maxRetries; i++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(fs, Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (IOException) when (i < maxRetries - 1)
            {
                Thread.Sleep(50 * (i + 1));
            }
        }
        // 最后一次尝试（抛出异常）
        using var fs2 = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader2 = new StreamReader(fs2, Encoding.UTF8);
        return reader2.ReadToEnd();
    }

    /// <summary>并发安全写入文件（原子写入：临时文件 + File.Move + 重试）。</summary>
    private static void WriteAllTextWithRetry(string path, string content, int maxRetries = 5)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = path + ".tmp";

        for (var i = 0; i < maxRetries; i++)
        {
            try
            {
                // 写入临时文件
                using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
                {
                    writer.Write(content);
                }

                // 原子替换
                File.Move(tempPath, path, overwrite: true);
                return;
            }
            catch (IOException) when (i < maxRetries - 1)
            {
                try { File.Delete(tempPath); } catch { }
                Thread.Sleep(50 * (i + 1));
            }
        }

        // 最后一次尝试（抛出异常）
        using (var fs2 = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer2 = new StreamWriter(fs2, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
        {
            writer2.Write(content);
        }
        File.Move(tempPath, path, overwrite: true);
    }
}
