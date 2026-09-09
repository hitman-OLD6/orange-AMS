using System.Text.Json.Nodes;

namespace Orange.Ams.Serialization;

/// <summary>
/// 归档写入器——模块在 WriteArchive 中通过此对象写入可持久化状态。
/// 包装 JsonObject，提供类型安全的写入方法。无状态模块无需调用任何方法（产出空 JsonObject）。
/// </summary>
public sealed class ArchiveWriter
{
    private readonly JsonObject _obj = new();

    /// <summary>写入字符串（可为 null）。</summary>
    public void Write(string key, string? value) => _obj[key] = value;

    /// <summary>写入 int。</summary>
    public void Write(string key, int value) => _obj[key] = value;

    /// <summary>写入 bool。</summary>
    public void Write(string key, bool value) => _obj[key] = value;

    /// <summary>写入 double。</summary>
    public void Write(string key, double value) => _obj[key] = value;

    /// <summary>写入 Guid（序列化为字符串）。</summary>
    public void Write(string key, Guid value) => _obj[key] = value.ToString();

    /// <summary>写入 DateTime（序列化为 ISO 8601 "O" 格式，可精确往返）。</summary>
    public void Write(string key, DateTime value) => _obj[key] = value.ToString("O");

    /// <summary>写入字符串数组（可为 null）。</summary>
    public void Write(string key, string[]? value)
    {
        if (value is null)
            _obj[key] = null;
        else
            _obj[key] = new JsonArray(value.Select(v => (JsonNode?)v).ToArray());
    }

    /// <summary>写入 JsonObject 子对象。</summary>
    public void Write(string key, JsonObject? value) => _obj[key] = value;

    /// <summary>写入 JsonArray 子数组。</summary>
    public void Write(string key, JsonArray? value) => _obj[key] = value;

    /// <summary>写入枚举（序列化为字符串）。</summary>
    public void WriteEnum<T>(string key, T value) where T : struct, Enum => _obj[key] = value.ToString();

    /// <summary>写入可空枚举（null 时不写入）。</summary>
    public void WriteNullableEnum<T>(string key, T? value) where T : struct, Enum
    {
        if (value.HasValue)
            _obj[key] = value.Value.ToString();
    }

    /// <summary>转换为 JsonObject（供 ModuleBase.Serialize 调用）。</summary>
    internal JsonObject ToJsonObject() => _obj;
}
