namespace Orange.Ams.Modules;

using System.Text.Json.Nodes;
using Orange.Ams.Editing;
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
        // grill-context-section-ordering：非唯一 system 改 user role
        var msg = new Message(Guid.NewGuid().ToString(), AuthorRole.User, new[] { new Fragment(Guid.NewGuid().ToString(), text) });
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

    // ===== IExternallyEditable（外部编辑，面向用户）=====

    /// <inheritdoc />
    /// <remarks>
    /// 快照暴露双数组键对（表单化协议，grill/ui-array-formalize）：
    /// - `entries`：全字段[索引包装]（hardInfoId/content/desc/kind/createdAt/updatedAt），供结构对齐；
    /// - `entriesMutable`：[可变字段]（content/desc/kind）[索引包装]，表单推断只渲染可变字段（createdAt 等不可编辑）。
    /// ApplySnapshot 直接读 `entries`（反表单化产物——完整数组）按 hardInfoId 匹配。
    /// </remarks>
    public EditSnapshotWriter WriteSnapshot()
    {
        var w = new EditSnapshotWriter();
        w.WriteType("HardInfoTableModule");
        var fullArr = new JsonArray();
        var mutableArr = new JsonArray();
        lock (_lock)
        {
            foreach (var e in _entries)
            {
                fullArr.Add(new JsonObject
                {
                    ["hardInfoId"] = e.HardInfoId,
                    ["content"] = e.Content,
                    ["desc"] = e.Desc,
                    ["kind"] = e.Kind,
                    ["createdAt"] = e.CreatedAt.ToString("O"),
                    ["updatedAt"] = e.UpdatedAt.ToString("O"),
                });
                mutableArr.Add(new JsonObject
                {
                    ["content"] = e.Content,
                    ["desc"] = e.Desc,
                    ["kind"] = e.Kind,
                });
            }
        }
        var (fullPacked, mutablePacked) = ArrayFormalizer.Formalize(fullArr, mutableArr);
        w.ToJsonObject()["entries"] = fullPacked;
        w.ToJsonObject()["entriesMutable"] = mutablePacked;
        return w;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Apply 按 hardInfoId 匹配旧条目更新 content/desc/kind（保留 createdAt，updatedAt=now）；
    /// hardInfoId 为空 → 新建（生成 GUID + now）；快照中缺失的旧条目 → 删除。content 为空条目跳过。
    /// </remarks>
    public void ApplySnapshot(EditSnapshotReader reader)
    {
        var arr = reader.GetJsonValue("entries") as JsonArray;
        if (arr is null)
            return;

        var incoming = new List<JsonObject>();
        foreach (var item in arr)
        {
            if (item is JsonObject jo)
                incoming.Add(jo);
        }

        lock (_lock)
        {
            var now = DateTime.UtcNow;
            var newEntries = new List<HardInfoEntry>(incoming.Count);
            foreach (var jo in incoming)
            {
                var content = jo["content"]?.GetValue<string>() ?? "";
                var desc = jo["desc"]?.GetValue<string>() ?? "";
                var kind = jo["kind"] is JsonValue kv ? kv.GetValue<string>() : null;
                if (string.IsNullOrWhiteSpace(content))
                    continue; // content 必填，跳过空条目

                var id = jo["hardInfoId"]?.GetValue<string>() ?? "";
                if (string.IsNullOrEmpty(id))
                {
                    // 新建条目
                    newEntries.Add(new HardInfoEntry(Guid.NewGuid().ToString("N"), content, desc,
                        string.IsNullOrWhiteSpace(kind) ? null : kind, now, now));
                    continue;
                }

                var existing = _entries.Find(e => e.HardInfoId == id);
                if (existing is not null)
                {
                    // 匹配更新：保留 createdAt，刷新 updatedAt
                    newEntries.Add(existing with
                    {
                        Content = content,
                        Desc = desc,
                        Kind = string.IsNullOrWhiteSpace(kind) ? null : kind,
                        UpdatedAt = now,
                    });
                }
                else
                {
                    // 未知 id：按新条目保留该 id
                    newEntries.Add(new HardInfoEntry(id, content, desc,
                        string.IsNullOrWhiteSpace(kind) ? null : kind, now, now));
                }
            }

            _entries.Clear();
            _entries.AddRange(newEntries);
        }
    }
}
