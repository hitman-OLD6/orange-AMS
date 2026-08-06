using System.Text.Json.Nodes;

namespace Orange.Ams.Serialization;

/// <summary>
/// 内存存档存储--测试与临时场景用。基于字典存储所有存档。
/// 线程安全（锁保护字典操作）。index/meta 用内存字典实现。
/// </summary>
public sealed class InMemoryArchiveStore : IArchiveStore
{
    private readonly Dictionary<string, JsonObject> _archives = new();
    private ArchiveIndex? _index;
    private readonly Dictionary<Guid, ArchiveMeta> _metas = new();
    private readonly Lock _lock = new();

    /// <inheritdoc />
    public string Save(Guid agentId, int version, JsonObject data, string relativePath = "")
    {
        ArgumentNullException.ThrowIfNull(data);
        var archiveId = ArchiveIdFormatter.Format(agentId, version);
        // 深拷贝避免外部修改影响已存储数据
        var copy = JsonNode.Parse(data.ToJsonString())!.AsObject();
        lock (_lock)
        {
            _archives[archiveId] = copy;
        }
        return archiveId;
    }

    /// <inheritdoc />
    public JsonObject? Load(string archiveId)
    {
        ArgumentNullException.ThrowIfNull(archiveId);
        lock (_lock)
        {
            if (!_archives.TryGetValue(archiveId, out var data))
                return null;
            // 返回深拷贝避免外部修改影响存储
            return JsonNode.Parse(data.ToJsonString())!.AsObject();
        }
    }

    /// <inheritdoc />
    public bool Exists(string archiveId)
    {
        ArgumentNullException.ThrowIfNull(archiveId);
        lock (_lock)
        {
            return _archives.ContainsKey(archiveId);
        }
    }

    /// <inheritdoc />
    public int GetLatestVersion(Guid agentId, string relativePath = "")
    {
        var prefix = agentId.ToString() + "#";
        int max = 0;
        lock (_lock)
        {
            foreach (var key in _archives.Keys)
            {
                if (key.StartsWith(prefix, StringComparison.Ordinal) &&
                    int.TryParse(key.AsSpan(prefix.Length), out var v) && v > max)
                {
                    max = v;
                }
            }
        }
        return max;
    }

    /// <inheritdoc />
    public IReadOnlyList<int> GetVersions(Guid agentId, string relativePath = "")
    {
        var prefix = agentId.ToString() + "#";
        var versions = new List<int>();
        lock (_lock)
        {
            foreach (var key in _archives.Keys)
            {
                if (key.StartsWith(prefix, StringComparison.Ordinal) &&
                    int.TryParse(key.AsSpan(prefix.Length), out var v))
                {
                    versions.Add(v);
                }
            }
        }
        versions.Sort();
        return versions;
    }

    /// <inheritdoc />
    public bool Delete(Guid agentId, int version, string relativePath = "")
    {
        var archiveId = ArchiveIdFormatter.Format(agentId, version);
        lock (_lock)
        {
            return _archives.Remove(archiveId);
        }
    }

    /// <inheritdoc />
    public ArchiveIndex? LoadIndex()
    {
        lock (_lock)
        {
            return _index;
        }
    }

    /// <inheritdoc />
    public void SaveIndex(ArchiveIndex index)
    {
        ArgumentNullException.ThrowIfNull(index);
        lock (_lock)
        {
            _index = index;
        }
    }

    /// <inheritdoc />
    public ArchiveMeta? LoadMeta(Guid mainAgentId)
    {
        lock (_lock)
        {
            return _metas.TryGetValue(mainAgentId, out var meta) ? meta : null;
        }
    }

    /// <inheritdoc />
    public void SaveMeta(Guid mainAgentId, ArchiveMeta meta)
    {
        ArgumentNullException.ThrowIfNull(meta);
        lock (_lock)
        {
            _metas[mainAgentId] = meta;
        }
    }

    /// <inheritdoc />
    public bool DeleteMainAgentArchive(Guid mainAgentId)
    {
        lock (_lock)
        {
            // 删除所有以该 agentId 开头的存档
            var keysToRemove = _archives.Keys
                .Where(k => ArchiveIdFormatter.TryParse(k, out var agentId, out _) && agentId == mainAgentId)
                .ToList();
            foreach (var key in keysToRemove)
                _archives.Remove(key);

            _metas.Remove(mainAgentId);

            // 从 index 移除
            if (_index is not null)
                _index.MainAgents.RemoveAll(e => e.AgentId == mainAgentId);

            return true;
        }
    }

    /// <inheritdoc />
    public ArchiveIndex RebuildIndex()
    {
        lock (_lock)
        {
            var index = new ArchiveIndex();
            // 内存存储无目录扫描概念，从 _archives 重建
            var mainAgentIds = new HashSet<Guid>();
            foreach (var key in _archives.Keys)
            {
                if (ArchiveIdFormatter.TryParse(key, out var agentId, out var version))
                {
                    // 简化：所有 agent 都视为主 agent（内存存储不区分嵌套）
                    mainAgentIds.Add(agentId);
                }
            }

            foreach (var agentId in mainAgentIds)
            {
                var latestVersion = GetLatestVersion(agentId);
                if (latestVersion == 0)
                    continue;

                var archiveId = ArchiveIdFormatter.Format(agentId, latestVersion);
                // 最新版本是否为自动存档（AutoSave 归档原因）
                var isAuto = _archives.TryGetValue(archiveId, out var data)
                    && data.GetNullableString("archiveReason") == ArchiveReason.AutoSave.ToString();
                index.MainAgents.Add(new MainAgentEntry
                {
                    AgentId = agentId,
                    DisplayName = $"Agent ({agentId.ToString("N")[..8]})",
                    AgentType = "Unknown",
                    CreatedAt = DateTimeOffset.UtcNow,
                    LastArchivedAt = DateTimeOffset.UtcNow,
                    LatestArchiveId = archiveId,
                    IsAuto = isAuto,
                });
            }

            return index;
        }
    }
}
