using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Orange.Ams.Serialization;

namespace Orange.Ams;

/// <summary>
/// 记忆文件服务--记忆系统（第四种框架托管的文档系统）的底层 I/O 服务。
/// 存储位置：{workspaceRoot}/.ams/memory/（与 .ams/archives/ 平级），常驻磁盘、与 agent 归档/读档解耦。
/// index 双注册表：index.json（权威）+ index.md（从简，窗口化加载）。
/// 每对记忆一个标题子目录：日志记忆 {memoryId}.json + 工作记忆 {memoryId}.md，共享 memoryId。
/// 路径限制到记忆根目录，防路径遍历。
/// </summary>
public sealed class MemoryFileService
{
    /// <summary>记忆根目录相对 workspaceRoot 的路径段。</summary>
    public const string MemoryRootSegment = "memory";

    private readonly string _root;

    /// <summary>创建记忆文件服务（root 为记忆根目录，即 {workspaceRoot}/.ams/memory）。</summary>
    public MemoryFileService(string memoryRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(memoryRoot);
        _root = memoryRoot;
    }

    /// <summary>从 workspaceRoot 创建记忆文件服务（root = Path.Combine(workspaceRoot, ".ams", "memory")）。</summary>
    public static MemoryFileService FromWorkspace(string workspaceRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        return new MemoryFileService(Path.Combine(workspaceRoot, ".ams", MemoryRootSegment));
    }

    /// <summary>记忆根目录。</summary>
    public string Root => _root;

    // ═══════════════════════════════════════════
    //  路径解析与验证
    // ═══════════════════════════════════════════

    /// <summary>校验 memoryId 并解析记忆目录绝对路径。memoryId 不允许路径分隔符/..，防路径遍历。</summary>
    public string ResolveMemoryDir(string memoryId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(memoryId);
        if (memoryId.Contains('/') || memoryId.Contains('\\') || memoryId.Contains(".."))
            throw new ArgumentException($"memoryId 含非法字符: {memoryId}");
        return Path.Combine(_root, memoryId);
    }

    /// <summary>记忆根目录 + 双 index 懒创建（幂等）。</summary>
    public void EnsureMemoryRoot()
    {
        Directory.CreateDirectory(_root);
        var indexJsonPath = Path.Combine(_root, "index.json");
        if (!File.Exists(indexJsonPath))
            File.WriteAllText(indexJsonPath, """{"memories":[]}""", Encoding.UTF8);

        var indexMdPath = Path.Combine(_root, "index.md");
        if (!File.Exists(indexMdPath))
            File.WriteAllText(indexMdPath, "# 记忆索引\n\n", Encoding.UTF8);
    }

    // ═══════════════════════════════════════════
    //  index 双注册表
    // ═══════════════════════════════════════════

    /// <summary>读取 index.json 的 memories 数组（不存在返回空数组）。</summary>
    public JsonArray ReadIndexJson()
    {
        EnsureMemoryRoot();
        var path = Path.Combine(_root, "index.json");
        if (!File.Exists(path))
            return new JsonArray();
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8));
            return node?["memories"] as JsonArray ?? new JsonArray();
        }
        catch
        {
            return new JsonArray();
        }
    }

    /// <summary>
    /// 原子写 index.json。结构 {"memories":[{memoryId,title,path,createdAt}]}。
    /// upsert：同 memoryId 已存在则更新，否则追加。
    /// </summary>
    public void WriteIndexJson(JsonArray entries)
    {
        EnsureMemoryRoot();
        // DeepClone：entries 可能来自 ReadIndexJson 的复用节点（已有父节点），
        // 直接放入新 JsonObject 会抛 "node already has a parent"
        var obj = new JsonObject { ["memories"] = entries?.DeepClone() ?? new JsonArray() };
        var json = obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        AtomicWrite(Path.Combine(_root, "index.json"), json);
    }

    /// <summary>读取 index.md（不存在返回空字符串）。</summary>
    public string ReadIndexMd()
    {
        EnsureMemoryRoot();
        var path = Path.Combine(_root, "index.md");
        return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";
    }

    /// <summary>原子写 index.md。</summary>
    public void WriteIndexMd(string content)
    {
        EnsureMemoryRoot();
        AtomicWrite(Path.Combine(_root, "index.md"), content ?? "");
    }

    // ═══════════════════════════════════════════
    //  记忆读写
    // ═══════════════════════════════════════════

    /// <summary>写入日志记忆：创建 {memoryId} 子目录 + {memoryId}.json + 更新 index.json/index.md。</summary>
    public void WriteLogMemory(string memoryId, string title, string requirement, string implementation, string process, string result)
    {
        EnsureMemoryRoot();
        var dir = ResolveMemoryDir(memoryId);
        Directory.CreateDirectory(dir);

        var createdAt = DateTime.UtcNow.ToString("O");
        var obj = new JsonObject
        {
            ["memoryId"] = memoryId,
            ["title"] = title ?? "",
            ["createdAt"] = createdAt,
            ["requirement"] = requirement ?? "",
            ["implementation"] = implementation ?? "",
            ["process"] = process ?? "",
            ["result"] = result ?? "",
        };
        AtomicWrite(Path.Combine(dir, $"{memoryId}.json"),
            obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        UpsertIndex(memoryId, title, Path.Combine(memoryId, $"{memoryId}.json"), createdAt);
    }

    /// <summary>写入工作记忆 {memoryId}.md（目录须已存在——日志记忆先于工作记忆）。</summary>
    public void WriteWorkMemory(string memoryId, string content)
    {
        var dir = ResolveMemoryDir(memoryId);
        if (!Directory.Exists(dir))
            throw new InvalidOperationException($"记忆目录不存在：{memoryId}。请先 CreateLogMemory 创建日志记忆。");
        AtomicWrite(Path.Combine(dir, $"{memoryId}.md"), content ?? "");
    }

    /// <summary>读取日志记忆。文件不存在返回 null。</summary>
    public LogMemoryData? ReadLogMemory(string memoryId)
    {
        var dir = ResolveMemoryDir(memoryId);
        var path = Path.Combine(dir, $"{memoryId}.json");
        if (!File.Exists(path))
            return null;
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) as JsonObject;
            if (node is null) return null;
            return new LogMemoryData(
                node.GetNullableString("memoryId") ?? memoryId,
                node.GetNullableString("title") ?? "",
                node.GetNullableString("createdAt") ?? "",
                node.GetNullableString("requirement") ?? "",
                node.GetNullableString("implementation") ?? "",
                node.GetNullableString("process") ?? "",
                node.GetNullableString("result") ?? "");
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读取工作记忆。文件不存在返回 null。</summary>
    public string? ReadWorkMemory(string memoryId)
    {
        var dir = ResolveMemoryDir(memoryId);
        var path = Path.Combine(dir, $"{memoryId}.md");
        return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
    }

    // ═══════════════════════════════════════════
    //  记忆锚点列表（Markdown 结构化区块，2026-08-12）
    //  未提交时工作记忆 = 锚点列表；提交时 StaticizeWorkMemory 退化为静态文本。
    // ═══════════════════════════════════════════

    /// <summary>锚点区块标题前缀。</summary>
    private const string AnchorHeadingPrefix = "## 记忆锚点: ";

    /// <summary>覆盖记录元信息行前缀（静态化时剔除）。</summary>
    private const string CoveredMetaPrefix = "[覆盖记录: ";

    /// <summary>解析工作记忆文件中的记忆锚点列表。文件不存在/无锚点返回空列表。</summary>
    public List<MemoryAnchorData> ReadMemoryAnchors(string memoryId)
    {
        var content = ReadWorkMemory(memoryId);
        if (string.IsNullOrEmpty(content))
            return new List<MemoryAnchorData>();

        var anchors = new List<MemoryAnchorData>();
        var lines = content.Replace("\r\n", "\n").Split('\n');
        int i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            if (!line.StartsWith(AnchorHeadingPrefix, StringComparison.Ordinal))
            {
                i++;
                continue;
            }

            var anchorId = line[AnchorHeadingPrefix.Length..].Trim();
            // 仅当区块含 [覆盖记录...] 元信息行时才视为锚点条目；静态化后的文本（元信息已剔除）不解析为锚点。
            i++; // 下一行应为 [覆盖记录: ...]
            if (i >= lines.Length || !lines[i].StartsWith(CoveredMetaPrefix, StringComparison.Ordinal))
            {
                // 静态文本区块（已提交）或损坏格式：跳过该标题区块直到下一个标题行/文件尾
                while (i < lines.Length && !lines[i].StartsWith(AnchorHeadingPrefix, StringComparison.Ordinal))
                    i++;
                continue;
            }
            var covered = new List<string>();
            var metaLine = lines[i][CoveredMetaPrefix.Length..];
            var endIdx = metaLine.LastIndexOf(']');
            if (endIdx >= 0)
                metaLine = metaLine[..endIdx];
            covered = metaLine.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            i++;

            var summaryLines = new List<string>();
            while (i < lines.Length && !lines[i].StartsWith(AnchorHeadingPrefix, StringComparison.Ordinal))
            {
                summaryLines.Add(lines[i]);
                i++;
            }
            var summary = string.Join("\n", summaryLines).Trim();

            anchors.Add(new MemoryAnchorData(anchorId, summary, covered));
        }
        return anchors;
    }

    /// <summary>在工作记忆末尾追加一个记忆锚点区块（原子写）。</summary>
    public void AppendMemoryAnchor(string memoryId, string anchorId, string summary, IReadOnlyList<string> coveredRecordIds)
    {
        var dir = ResolveMemoryDir(memoryId);
        if (!Directory.Exists(dir))
            throw new InvalidOperationException($"记忆目录不存在：{memoryId}。请先 CreateLogMemory 创建日志记忆。");

        var sb = new StringBuilder();
        var existing = ReadWorkMemory(memoryId);
        if (!string.IsNullOrWhiteSpace(existing))
        {
            sb.Append(existing.TrimEnd());
            sb.Append('\n');
        }
        sb.AppendLine(AnchorHeadingPrefix + anchorId);
        sb.AppendLine(CoveredMetaPrefix + string.Join(", ", coveredRecordIds) + "]");
        sb.AppendLine(summary);
        sb.AppendLine();

        AtomicWrite(Path.Combine(dir, $"{memoryId}.md"), sb.ToString());
    }

    /// <summary>移除指定记忆锚点区块（含摘要与覆盖记录元信息行）。返回是否移除成功。</summary>
    public bool RemoveMemoryAnchor(string memoryId, string anchorId)
    {
        var content = ReadWorkMemory(memoryId);
        if (string.IsNullOrEmpty(content))
            return false;

        var lines = content.Replace("\r\n", "\n").Split('\n').ToList();
        // 找到目标锚点区块的起始与结束行（含空行）。
        int start = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].StartsWith(AnchorHeadingPrefix, StringComparison.Ordinal)
                && lines[i][AnchorHeadingPrefix.Length..].Trim() == anchorId)
            {
                start = i;
                break;
            }
        }
        if (start < 0)
            return false;

        int end = start;
        while (end + 1 < lines.Count
               && !lines[end + 1].StartsWith(AnchorHeadingPrefix, StringComparison.Ordinal))
            end++;

        // 区块去除尾部空行，同时吃掉区块后相邻空行，避免残留空行堆积。
        lines.RemoveRange(start, end - start + 1);
        while (start < lines.Count && string.IsNullOrWhiteSpace(lines[start]))
            lines.RemoveAt(start);

        AtomicWrite(Path.Combine(ResolveMemoryDir(memoryId), $"{memoryId}.md"), string.Join("\n", lines));
        return true;
    }

    /// <summary>查询 recordId 是否已被任一记忆锚点覆盖（查重，QI12）。</summary>
    public bool HasCoveredRecord(string memoryId, string recordId)
        => ReadMemoryAnchors(memoryId).Any(a => a.CoveredRecordIds.Contains(recordId));

    /// <summary>
    /// 工作记忆静态化：将锚点列表合并为纯 Markdown 静态文本（剔除 [覆盖记录...] 元信息行）。
    /// 锚点标题与摘要保留，作为已剥离任务的静态沉淀。
    /// </summary>
    public void StaticizeWorkMemory(string memoryId)
    {
        var dir = ResolveMemoryDir(memoryId);
        if (!Directory.Exists(dir))
            throw new InvalidOperationException($"记忆目录不存在：{memoryId}。");

        var content = ReadWorkMemory(memoryId) ?? "";
        var lines = content.Replace("\r\n", "\n").Split('\n');
        var sb = new StringBuilder();
        foreach (var line in lines)
        {
            // 剔除覆盖记录元信息行；空行合并时保留结构
            if (line.StartsWith(CoveredMetaPrefix, StringComparison.Ordinal))
                continue;
            sb.AppendLine(line);
        }
        AtomicWrite(Path.Combine(dir, $"{memoryId}.md"), sb.ToString());
    }

    // ═══════════════════════════════════════════
    //  内部方法
    // ═══════════════════════════════════════════

    /// <summary>upsert index.json 中的 memories 条目 + 追加 index.md 标题行。</summary>
    private void UpsertIndex(string memoryId, string? title, string relativePath, string createdAt)
    {
        var entries = ReadIndexJson();
        JsonObject? existing = null;
        foreach (var item in entries)
        {
            if (item is JsonObject obj && obj.GetNullableString("memoryId") == memoryId)
            {
                existing = obj;
                break;
            }
        }

        if (existing is not null)
        {
            existing["title"] = title ?? "";
            existing["path"] = relativePath;
            existing["createdAt"] = createdAt;
        }
        else
        {
            entries.Add(new JsonObject
            {
                ["memoryId"] = memoryId,
                ["title"] = title ?? "",
                ["path"] = relativePath,
                ["createdAt"] = createdAt,
            });
        }
        WriteIndexJson(entries);

        // index.md 从简：标题行追加（幂等——已存在同标题行则跳过）
        var md = ReadIndexMd();
        var titleLine = $"- {title ?? ""} (`{memoryId}`)";
        if (!md.Contains(titleLine))
        {
            var newMd = md.TrimEnd() + "\n" + titleLine + "\n";
            WriteIndexMd(newMd);
        }
    }

    /// <summary>原子写：写临时文件后 File.Move 覆盖。</summary>
    private static void AtomicWrite(string path, string content)
    {
        var tmpPath = path + ".tmp";
        File.WriteAllText(tmpPath, content, new UTF8Encoding(false));
        File.Move(tmpPath, path, overwrite: true);
    }
}

/// <summary>日志记忆数据（json 字段镜像）。</summary>
public sealed record LogMemoryData(
    string MemoryId,
    string Title,
    string CreatedAt,
    string Requirement,
    string Implementation,
    string Process,
    string Result);

/// <summary>记忆锚点数据（工作记忆锚点列表条目）。</summary>
public sealed record MemoryAnchorData(
    string AnchorId,
    string Summary,
    IReadOnlyList<string> CoveredRecordIds);
