using System.Text.Json.Nodes;

namespace Orange.Ams.Serialization;

/// <summary>
/// JsonObject 读取辅助扩展——简化归档反序列化中的类型安全取值。
/// </summary>
internal static class JsonExtensions
{
    /// <summary>读取 bool 属性（不存在或 null 返回默认值）。</summary>
    public static bool GetBool(this JsonObject obj, string key, bool defaultValue = false)
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is not null)
            return node.GetValue<bool>();
        return defaultValue;
    }

    /// <summary>读取 int 属性（不存在或 null 返回默认值）。</summary>
    public static int GetInt(this JsonObject obj, string key, int defaultValue = 0)
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is not null)
            return node.GetValue<int>();
        return defaultValue;
    }

    /// <summary>读取 int? 属性（不存在或 null 返回 null）。</summary>
    public static int? GetNullableInt(this JsonObject obj, string key)
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is not null)
            return node.GetValue<int>();
        return null;
    }

    /// <summary>读取 double 属性（不存在或 null 返回默认值）。</summary>
    public static double GetDouble(this JsonObject obj, string key, double defaultValue = 0)
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is not null)
            return node.GetValue<double>();
        return defaultValue;
    }

    /// <summary>读取 double? 属性（不存在或 null 返回 null）。</summary>
    public static double? GetNullableDouble(this JsonObject obj, string key)
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is not null)
            return node.GetValue<double>();
        return null;
    }

    /// <summary>读取 string 属性（不存在或 null 返回默认值）。</summary>
    public static string GetString(this JsonObject obj, string key, string defaultValue = "")
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is not null)
            return node.GetValue<string>();
        return defaultValue;
    }

    /// <summary>读取可空 string 属性（不存在或 null 返回 null）。</summary>
    public static string? GetNullableString(this JsonObject obj, string key)
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is not null)
            return node.GetValue<string>();
        return null;
    }

    /// <summary>读取 JsonObject 子对象（不存在或非对象返回 null）。</summary>
    public static JsonObject? GetObject(this JsonObject obj, string key)
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is JsonObject jo)
            return jo;
        return null;
    }

    /// <summary>读取 JsonArray 子数组（不存在或非数组返回 null）。</summary>
    public static JsonArray? GetArray(this JsonObject obj, string key)
    {
        if (obj.TryGetPropertyValue(key, out var node) && node is JsonArray ja)
            return ja;
        return null;
    }
}
