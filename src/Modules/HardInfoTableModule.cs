namespace Orange.Ams.Modules;

using System.Text.Json.Nodes;
using Orange.Ams.Serialization;

/// <summary>硬信息条目。</summary>
public sealed record HardInfoEntry(
    string HardInfoId,
    string Content,
    string Desc,
    string? Kind,
    DateTime CreatedAt,
    DateTime UpdatedAt);

/// <summary>
/// 硬信息表模块——从原项目完整移植。对所有 Role 默认可见。
/// 注入 "hard-info-table" section，有数据时渲染 Markdown 列表，无数据时不输出。
/// </summary>
[ContextContributor(100)]
public sealed class HardInfoTableModule : ModuleBase, IContextContributor
{
    private readonly List<HardInfoEntry> _entries = new();
    private readonly Lock _lock = new();

    public IReadOnlyList<HardInfoEntry> Entries
    {
        get { lock (_lock) return _entries.AsReadOnly(); }
    }

    public HardInfoEntry Upsert(string? hardInfoId, string content, string desc, string? kind)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new ArgumentException("硬信息 content 不能为空。");
        if (string.IsNullOrWhiteSpace(desc))
            throw new ArgumentException("硬信息 desc 不能为空。");

        var now = DateTime.UtcNow;
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(hardInfoId))
            {
                var idx = _entries.FindIndex(e => string.Equals(e.HardInfoId, hardInfoId, StringComparison.Ordinal));
                if (idx >= 0)
                {
                    var updated = _entries[idx] with { Content = content, Desc = desc, Kind = string.IsNullOrWhiteSpace(kind) ? null : kind, UpdatedAt = now };
                    _entries[idx] = updated;
                    return updated;
                }
            }
            var entry = new HardInfoEntry(
                string.IsNullOrWhiteSpace(hardInfoId) ? Guid.NewGuid().ToString("N") : hardInfoId!,
                content, desc, string.IsNullOrWhiteSpace(kind) ? null : kind, now, now);
            _entries.Add(entry);
            return entry;
        }
    }

    public bool Delete(string hardInfoId)
    {
        lock (_lock)
        {
            var idx = _entries.FindIndex(e => string.Equals(e.HardInfoId, hardInfoId, StringComparison.Ordinal));
            if (idx < 0) return false;
            _entries.RemoveAt(idx);
            return true;
        }
    }

    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        List<HardInfoEntry> snapshot;
        lock (_lock) snapshot = _entries.ToList();
        if (snapshot.Count == 0) return operations;

        var text = BuildMarkdown(snapshot);
        var msg = new Message(Guid.NewGuid().ToString(), AuthorRole.System, new[] { new Fragment(Guid.NewGuid().ToString(), text) });
        operations.Add(new InjectOperation("hard-info-table", new SingleMessageEntry(Guid.NewGuid().ToString(), msg)));
        return operations;
    }

    private static string BuildMarkdown(List<HardInfoEntry> entries)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("# 硬信息表");
        sb.AppendLine();
        foreach (var e in entries)
        {
            var kind = string.IsNullOrWhiteSpace(e.Kind) ? "other" : e.Kind;
            sb.AppendLine($"- [{kind}] {e.Content}");
            sb.AppendLine($"  说明：{e.Desc}");
        }
        return sb.ToString();
    }

    // ===== 归档 =====

    protected override void WriteArchive(ArchiveWriter writer)
    {
        List<HardInfoEntry> snapshot;
        lock (_lock) snapshot = _entries.ToList();
        var array = new JsonArray();
        foreach (var e in snapshot)
        {
            array.Add(new JsonObject
            {
                ["hardInfoId"] = e.HardInfoId,
                ["content"] = e.Content,
                ["desc"] = e.Desc,
                ["kind"] = e.Kind,
                ["createdAt"] = e.CreatedAt.ToString("O"),
                ["updatedAt"] = e.UpdatedAt.ToString("O"),
            });
        }
        writer.Write("entries", array);
    }

    protected override void ReadArchive(ArchiveReader reader)
    {
        lock (_lock)
        {
            _entries.Clear();
            if (reader.ReadArray("entries") is { } arr)
            {
                foreach (var item in arr)
                {
                    if (item is JsonObject obj)
                    {
                        _entries.Add(new HardInfoEntry(
                            obj.GetString("hardInfoId", Guid.NewGuid().ToString("N")),
                            obj.GetString("content", ""),
                            obj.GetString("desc", ""),
                            obj.GetNullableString("kind"),
                            ParseDt(obj, "createdAt"),
                            ParseDt(obj, "updatedAt")));
                    }
                }
            }
        }
    }

    private static DateTime ParseDt(JsonObject obj, string key)
    {
        var s = obj.GetNullableString(key);
        return !string.IsNullOrEmpty(s) && DateTime.TryParse(s, out var d) ? d : DateTime.UtcNow;
    }
}
