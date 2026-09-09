using System.Text.Json.Nodes;

namespace Orange.Ams.Serialization;

/// <summary>
/// 归档读取器——模块在 ReadArchive 中通过此对象读取可持久化状态。
/// 包装 JsonObject，提供类型安全的读取方法，键不存在或 null 时返回默认值。
/// </summary>
public sealed class ArchiveReader
{
    private readonly JsonObject _obj;

    internal ArchiveReader(JsonObject obj) => _obj = obj;

    /// <summary>读取字符串（不存在或 null 返回默认值）。</summary>
    public string ReadString(string key, string defaultValue = "")
        => TryGet(key, out var n) && n is not null ? n.GetValue<string>() : defaultValue;

    /// <summary>读取 int（不存在或 null 返回默认值）。</summary>
    public int ReadInt(string key, int defaultValue = 0)
        => TryGet(key, out var n) && n is not null ? n.GetValue<int>() : defaultValue;

    /// <summary>读取 bool（不存在或 null 返回默认值）。</summary>
    public bool ReadBool(string key, bool defaultValue = false)
        => TryGet(key, out var n) && n is not null ? n.GetValue<bool>() : defaultValue;

    /// <summary>读取 double（不存在或 null 返回默认值）。</summary>
    public double ReadDouble(string key, double defaultValue = 0)
        => TryGet(key, out var n) && n is not null ? n.GetValue<double>() : defaultValue;

    /// <summary>读取可空 int（不存在或 null 返回 null）。</summary>
    public int? ReadNullableInt(string key)
        => TryGet(key, out var n) && n is not null ? n.GetValue<int>() : null;

    /// <summary>读取可空 double（不存在或 null 返回 null）。</summary>
    public double? ReadNullableDouble(string key)
        => TryGet(key, out var n) && n is not null ? n.GetValue<double>() : null;

    /// <summary>读取可空字符串（不存在或 null 返回 null）。</summary>
    public string? ReadNullableString(string key)
        => TryGet(key, out var n) && n is not null ? n.GetValue<string>() : null;

    /// <summary>读取可空字符串数组（不存在或 null 返回 null）。</summary>
    public string[]? ReadNullableStringArray(string key)
    {
        if (!TryGet(key, out var n) || n is null)
            return null;
        if (n is JsonArray ja)
            return ja.Select(v => v?.GetValue<string>() ?? "").ToArray();
        return null;
    }

    /// <summary>读取 JsonObject 子对象（不存在或非对象返回 null）。</summary>
    public JsonObject? ReadObject(string key)
        => TryGet(key, out var n) && n is JsonObject jo ? jo : null;

    /// <summary>读取嵌套对象为 ArchiveReader（不存在或非对象返回 null）。</summary>
    public ArchiveReader? ReadReader(string key)
        => TryGet(key, out var n) && n is JsonObject jo ? new ArchiveReader(jo) : null;

    /// <summary>读取 JsonArray 子数组（不存在或非数组返回 null）。</summary>
    public JsonArray? ReadArray(string key)
        => TryGet(key, out var n) && n is JsonArray ja ? ja : null;

    /// <summary>读取 Guid（不存在或解析失败返回默认值）。</summary>
    public Guid ReadGuid(string key, Guid defaultValue = default)
    {
        var s = ReadNullableString(key);
        return !string.IsNullOrEmpty(s) && Guid.TryParse(s, out var v) ? v : defaultValue;
    }

    /// <summary>读取 DateTime（ISO 8601 格式，不存在或解析失败返回默认值）。</summary>
    public DateTime ReadDateTime(string key, DateTime defaultValue = default)
    {
        var s = ReadNullableString(key);
        return !string.IsNullOrEmpty(s) && DateTime.TryParse(s, out var v) ? v : defaultValue;
    }

    /// <summary>读取枚举（不存在或解析失败返回默认值）。</summary>
    public T ReadEnum<T>(string key, T defaultValue) where T : struct, Enum
    {
        var s = ReadNullableString(key);
        return !string.IsNullOrEmpty(s) && Enum.TryParse<T>(s, out var v) ? v : defaultValue;
    }

    /// <summary>读取可空枚举（不存在或 null 返回 null）。</summary>
    public T? ReadNullableEnum<T>(string key) where T : struct, Enum
    {
        var s = ReadNullableString(key);
        return !string.IsNullOrEmpty(s) && Enum.TryParse<T>(s, out var v) ? v : null;
    }

    /// <summary>读取底层 JsonObject 所有键值对（供 ConfigBase 黑板字典模式遍历）。</summary>
    internal IReadOnlyDictionary<string, JsonNode?> ReadAllValues()
    {
        var result = new Dictionary<string, JsonNode?>();
        foreach (var (key, value) in _obj)
        {
            result[key] = value;
        }
        return result;
    }

    private bool TryGet(string key, out JsonNode? node)
        => _obj.TryGetPropertyValue(key, out node) && node is not null;
}
