using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orange.Ams.Serialization;

/// <summary>
/// 文件系统存档存储--生产用。
/// 嵌套目录结构：
///   {workspaceRoot}/.ams/archives/index.json                    ← 框架级索引
///   {workspaceRoot}/.ams/archives/{mainAgentId}/{version}.json   ← 主 agent 存档
///   {workspaceRoot}/.ams/archives/{mainAgentId}/meta.json        ← 主 agent 级元数据
///   {workspaceRoot}/.ams/archives/{mainAgentId}/children/{subAgentId}/{version}.json  ← 子 agent 存档
/// 存档 ID 格式：{agentId}#{version}。
/// 归档写入 .ams 受保护目录，通用工具无法读取（防越狱）。
/// 
/// relativePath 语义：相对于 BaseDirectory 的完整目录路径。
/// 主 agent：relativePath = "{mainAgentId}"（即 agentId.ToString()）。
/// 子 agent：relativePath = "{mainAgentId}/children/{subAgentId}"（递归拼接）。
/// </summary>
public sealed class FileSystemArchiveStore : IArchiveStore
{
    private readonly string _workspaceRoot;

    /// <inheritdoc />
    public string BaseDirectory => Path.Combine(_workspaceRoot, ".ams", "archives");

    /// <summary>创建文件系统存档存储。</summary>
    /// <param name="workspaceRoot">Workspace 根路径，存档写入其下 archives 子目录。</param>
    public FileSystemArchiveStore(string workspaceRoot)
    {
        _workspaceRoot = workspaceRoot ?? throw new ArgumentNullException(nameof(workspaceRoot));
    }

    // ═══════════════════════════════════════════
    //  Save / Load / Exists / GetLatestVersion
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    public string Save(Guid agentId, int version, JsonObject data, string relativePath = "")
    {
        ArgumentNullException.ThrowIfNull(data);
        var archiveId = ArchiveIdFormatter.Format(agentId, version);
        // relativePath 是相对于 BaseDirectory 的完整目录路径
        // 主 agent：relativePath = "{mainAgentId}"
        // 子 agent：relativePath = "{mainAgentId}/children/{subAgentId}"
        var dir = string.IsNullOrEmpty(relativePath)
            ? Path.Combine(BaseDirectory, agentId.ToString())
            : Path.Combine(BaseDirectory, relativePath);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, version + ".json");
        File.WriteAllText(path, data.ToJsonString());
        return archiveId;
    }

    /// <inheritdoc />
    public JsonObject? Load(string archiveId)
    {
        ArgumentNullException.ThrowIfNull(archiveId);
        if (!ArchiveIdFormatter.TryParse(archiveId, out var agentId, out var version))
            return null;

        var path = ResolveArchivePath(agentId, version);
        if (path is null || !File.Exists(path))
            return null;
        var json = File.ReadAllText(path);
        return JsonNode.Parse(json)?.AsObject();
    }

    /// <inheritdoc />
    public bool Exists(string archiveId)
    {
        ArgumentNullException.ThrowIfNull(archiveId);
        if (!ArchiveIdFormatter.TryParse(archiveId, out var agentId, out var version))
            return false;
        var path = ResolveArchivePath(agentId, version);
        return path is not null && File.Exists(path);
    }

    /// <inheritdoc />
    public int GetLatestVersion(Guid agentId, string relativePath = "")
    {
        var dir = string.IsNullOrEmpty(relativePath)
            ? Path.Combine(BaseDirectory, agentId.ToString())
            : Path.Combine(BaseDirectory, relativePath);
        if (!Directory.Exists(dir))
            return 0;
        int max = 0;
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (int.TryParse(name, out var v) && v > max)
                max = v;
        }
        return max;
    }

    /// <inheritdoc />
    public IReadOnlyList<int> GetVersions(Guid agentId, string relativePath = "")
    {
        var dir = string.IsNullOrEmpty(relativePath)
            ? Path.Combine(BaseDirectory, agentId.ToString())
            : Path.Combine(BaseDirectory, relativePath);
        if (!Directory.Exists(dir))
            return Array.Empty<int>();

        var versions = new List<int>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            // int.TryParse 天然过滤 meta.json 等非版本文件
            var name = Path.GetFileNameWithoutExtension(file);
            if (int.TryParse(name, out var v))
                versions.Add(v);
        }
        versions.Sort();
        return versions;
    }

    /// <inheritdoc />
    public bool Delete(Guid agentId, int version, string relativePath = "")
    {
        var dir = string.IsNullOrEmpty(relativePath)
            ? Path.Combine(BaseDirectory, agentId.ToString())
            : Path.Combine(BaseDirectory, relativePath);
        var path = Path.Combine(dir, version + ".json");
        if (!File.Exists(path))
            return false;

        File.Delete(path);
        return true;
    }

    // ═══════════════════════════════════════════
    //  路径定位（Load/Exists 内部使用）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 解析存档文件路径。先尝试主 agent 路径，未命中则查 meta.json 定位子 agent 路径。
    /// </summary>
    private string? ResolveArchivePath(Guid agentId, int version)
    {
        // 1. 尝试主 agent 路径：{agentId}/{version}.json
        var mainPath = Path.Combine(BaseDirectory, agentId.ToString(), version + ".json");
        if (File.Exists(mainPath))
            return mainPath;

        // 2. 查所有主 agent 目录的 meta.json 定位子 agent 路径
        var (mainAgentId, relativePath) = FindLocationInAllMetas(agentId);
        if (mainAgentId == Guid.Empty || relativePath is null)
            return null;

        var subPath = Path.Combine(BaseDirectory, mainAgentId.ToString(), relativePath, version + ".json");
        return File.Exists(subPath) ? subPath : null;
    }

    /// <summary>遍历所有主 agent 的 meta.json，查找 agentId 所属的主 agent ID + relativePath。</summary>
    private (Guid mainAgentId, string? relativePath) FindLocationInAllMetas(Guid agentId)
    {
        if (!Directory.Exists(BaseDirectory))
            return (Guid.Empty, null);

        foreach (var dir in Directory.EnumerateDirectories(BaseDirectory))
        {
            var dirName = Path.GetFileName(dir);
            if (!Guid.TryParse(dirName, out var mainId))
                continue;

            var meta = LoadMeta(mainId);
            if (meta is null)
                continue;

            // agentId 是主 agent 自身
            if (meta.MainAgentId == agentId)
                return (mainId, "");

            // 在子树中查找
            var relativePath = FindRelativePathInMetaChildren(meta.Children, agentId);
            if (relativePath is not null)
                return (mainId, relativePath);
        }
        return (Guid.Empty, null);
    }

    /// <summary>递归查找 meta 子树中 agentId 的 relativePath（相对于主 agent 目录）。</summary>
    private static string? FindRelativePathInMetaChildren(List<MetaChildEntry> children, Guid agentId)
    {
        foreach (var child in children)
        {
            if (child.AgentId == agentId)
                return child.RelativePath;

            // 孙节点的 relativePath 已包含完整路径（children/{subId}/children/{subSubId}）
            var found = FindRelativePathInMetaChildren(child.Children, agentId);
            if (found is not null)
                return found;
        }
        return null;
    }

    // ═══════════════════════════════════════════
    //  index.json / meta.json 读写
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    public ArchiveIndex? LoadIndex()
    {
        var path = Path.Combine(BaseDirectory, "index.json");
        if (!File.Exists(path))
            return null;
        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<ArchiveIndex>(json);
        }
        catch
        {
            return null;
        }
    }

    /// <inheritdoc />
    public void SaveIndex(ArchiveIndex index)
    {
        ArgumentNullException.ThrowIfNull(index);
        Directory.CreateDirectory(BaseDirectory);
        var path = Path.Combine(BaseDirectory, "index.json");
        var json = JsonSerializer.Serialize(index, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
    }

    /// <inheritdoc />
    public ArchiveMeta? LoadMeta(Guid mainAgentId)
    {
        var path = Path.Combine(BaseDirectory, mainAgentId.ToString(), "meta.json");
        if (!File.Exists(path))
            return null;
        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<ArchiveMeta>(json);
        }
        catch
        {
            return null;
        }
    }

    /// <inheritdoc />
    public void SaveMeta(Guid mainAgentId, ArchiveMeta meta)
    {
        ArgumentNullException.ThrowIfNull(meta);
        var dir = Path.Combine(BaseDirectory, mainAgentId.ToString());
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "meta.json");
        var json = JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
    }

    // ═══════════════════════════════════════════
    //  at-snapshot.json 管理（阶段 4 G4）
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    public void SaveSnapshot(Guid mainAgentId, JsonObject snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var dir = Path.Combine(BaseDirectory, mainAgentId.ToString());
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "at-snapshot.json");
        File.WriteAllText(path, snapshot.ToJsonString());
    }

    /// <inheritdoc />
    public JsonObject? LoadSnapshot(Guid mainAgentId)
    {
        var path = Path.Combine(BaseDirectory, mainAgentId.ToString(), "at-snapshot.json");
        if (!File.Exists(path))
            return null;
        var json = File.ReadAllText(path);
        return JsonNode.Parse(json)?.AsObject();
    }

    // ═══════════════════════════════════════════
    //  删除 + 重建索引
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    public bool DeleteSubAgentArchives(Guid mainAgentId, Guid subAgentId)
    {
        var dir = Path.Combine(BaseDirectory, mainAgentId.ToString(), "children", subAgentId.ToString());
        if (!Directory.Exists(dir))
            return true; // 已不存在视为成功（幂等）

        try
        {
            // 递归删除：含全部版本 + 递归后代子目录（children/{sub}/children/{subSub}/...）
            Directory.Delete(dir, recursive: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <inheritdoc />
    public bool DeleteMainAgentArchive(Guid mainAgentId)
    {
        var dir = Path.Combine(BaseDirectory, mainAgentId.ToString());
        if (!Directory.Exists(dir))
            return true; // 已不存在视为成功

        try
        {
            Directory.Delete(dir, recursive: true);
            return true;
        }
        catch
        {
            // 检查是否损坏（目录中无 .json = 已损坏；排除 meta.json/at-snapshot.json 元数据文件）
            var jsonFiles = Directory.GetFiles(dir, "*.json", SearchOption.TopDirectoryOnly)
                .Where(f => Path.GetFileName(f) is not ("meta.json" or "at-snapshot.json"))
                .ToArray();
            return jsonFiles.Length == 0;
        }
    }

    /// <inheritdoc />
    public ArchiveIndex RebuildIndex()
    {
        var index = new ArchiveIndex();
        if (!Directory.Exists(BaseDirectory))
            return index;

        foreach (var agentDir in Directory.EnumerateDirectories(BaseDirectory))
        {
            var dirName = Path.GetFileName(agentDir);
            if (!Guid.TryParse(dirName, out var mainAgentId))
                continue;

            // 损坏检测：目录中无 .json 存档文件（排除 meta.json/at-snapshot.json 元数据文件）
            var jsonFiles = Directory.GetFiles(agentDir, "*.json", SearchOption.TopDirectoryOnly)
                .Where(f => Path.GetFileName(f) is not ("meta.json" or "at-snapshot.json"))
                .ToArray();
            if (jsonFiles.Length == 0)
                continue; // 损坏归档，跳过

            // 读取最新版本存档提取元数据
            int latestVersion = 0;
            foreach (var file in jsonFiles)
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (int.TryParse(name, out var v) && v > latestVersion)
                    latestVersion = v;
            }

            if (latestVersion == 0)
                continue;

            var archiveId = ArchiveIdFormatter.Format(mainAgentId, latestVersion);
            var entry = ExtractMainAgentEntry(mainAgentId, agentDir, latestVersion, archiveId);
            if (entry is not null)
                index.MainAgents.Add(entry);
        }

        return index;
    }

    /// <summary>从存档 JSON 片段提取主 agent 元数据（只读 RoleModule 片段，不完整反序列化）。非主 agent 返回 null。</summary>
    private static MainAgentEntry? ExtractMainAgentEntry(Guid mainAgentId, string agentDir, int latestVersion, string archiveId)
    {
        var archivePath = Path.Combine(agentDir, latestVersion + ".json");
        if (!File.Exists(archivePath))
            return null;

        try
        {
            var json = File.ReadAllText(archivePath);
            var root = JsonNode.Parse(json)?.AsObject();
            if (root is null)
                return null;

            // 从 modules 数组找 RoleModule 提取 roleId + AtTitleModule 提取 title。
            // 2026-08-24 主 agent 间委托：RebuildIndex 只扫描 .ams/archives 顶层目录（子 agent 在 children/ 子目录下），
            // 顶层目录必为主 agent 归档，故不再用 DelegationModule 槽 parentAgentId 反推主/子（主 agent 接受委托后槽 parentAgentId 非空，反推会误删）。
            string roleId = "Unknown";
            string title = "";
            var modulesArray = root.GetArray("modules");
            if (modulesArray is not null)
            {
                foreach (var item in modulesArray)
                {
                    if (item is not JsonObject moduleObj)
                        continue;
                    var typeName = moduleObj.GetNullableString("typeName");
                    if (typeName == "RoleModule")
                    {
                        var data = moduleObj.GetObject("data");
                        roleId = data?.GetNullableString("roleId") ?? "Unknown";
                    }
                    else if (typeName == "AtTitleModule")
                    {
                        var data = moduleObj.GetObject("data");
                        title = data?.GetNullableString("title") ?? "";
                    }
                }
            }

            // 从存档读取 timestamp
            var timestampStr = root.GetNullableString("timestamp");
            DateTimeOffset timestamp = DateTimeOffset.TryParse(timestampStr, out var ts) ? ts : DateTimeOffset.UtcNow;

            // 最新版本是否为自动存档（AutoSave 归档原因）
            var isAuto = root.GetNullableString("archiveReason") == ArchiveReason.AutoSave.ToString();

            var idShort = mainAgentId.ToString("N")[..8];
            var displayName = $"{roleId} ({idShort})";

            // 收集子 agent ID（从 meta.json）
            var childAgentIds = new List<Guid>();
            var metaPath = Path.Combine(agentDir, "meta.json");
            if (File.Exists(metaPath))
            {
                try
                {
                    var metaJson = File.ReadAllText(metaPath);
                    var meta = JsonSerializer.Deserialize<ArchiveMeta>(metaJson);
                    if (meta is not null)
                    {
                        foreach (var child in meta.Children)
                            childAgentIds.Add(child.AgentId);
                    }
                }
                catch { /* meta 损坏则跳过 */ }
            }

            return new MainAgentEntry
            {
                AgentId = mainAgentId,
                DisplayName = displayName,
                Title = title,
                AgentType = roleId,
                CreatedAt = timestamp,
                LastArchivedAt = timestamp,
                LatestArchiveId = archiveId,
                ChildAgentIds = childAgentIds,
                IsAuto = isAuto,
            };
        }
        catch
        {
            return null;
        }
    }

}
