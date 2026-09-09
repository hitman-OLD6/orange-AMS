using System.Collections;
using System.Text.Json.Nodes;
using System.Text.Json;

namespace Orange.Ams.Editing;

/// <summary>
/// 编辑快照写入器--模块在 <see cref="IExternallyEditable.WriteSnapshot"/> 中通过此对象写入可变字段快照。
/// 与 <see cref="Orange.Ams.Serialization.ArchiveWriter"/> 完全分离（编辑专用，不复用归档格式）。
/// 包装 JsonObject，提供泛型 <see cref="Write{T}"/> 自动按类型分发序列化，嵌套对象自动递归。
/// </summary>
public sealed class EditSnapshotWriter
{
    private readonly JsonObject _obj = new();

    /// <summary>写入类型名字段（__type），供桥接层编辑策略注册表匹配。模块在 WriteSnapshot 开头调用。</summary>
    public void WriteType(string typeName) => _obj["__type"] = typeName;

    /// <summary>
    /// 泛型写入，按 T 类型分发：
    /// - 基本类型（string/int/bool/double/DateTime/Guid/enum）直接转 JsonValue。
    /// - 实现 <see cref="IExternallyEditable"/> 的类型递归调其 WriteSnapshot 得子 JsonObject。
    /// - 集合类型（IEnumerable）建 JsonArray，元素递归处理。
    /// - 其他类型用 System.Text.Json 序列化为 JsonObject。
    /// </summary>
    public void Write<T>(string key, T value)
    {
        ArgumentNullException.ThrowIfNull(key);
        _obj[key] = ToJsonNode(value);
    }

    /// <summary>输出内部 JsonObject（供 IExternallyEditable.WriteSnapshot 返回 + writer 递归取子对象）。</summary>
    public JsonObject ToJsonObject() => _obj;

    private static JsonNode? ToJsonNode<T>(T value)
    {
        if (value is null) return null;

        // 基本类型
        switch (value)
        {
            case string s: return s;
            case int i: return i;
            case long l: return l;
            case bool b: return b;
            case double d: return d;
            case float f: return f;
            case decimal dec: return dec;
            case DateTime dt: return dt.ToString("O");
            case DateTimeOffset dto: return dto.ToString("O");
            case Guid g: return g.ToString();
            case Enum e: return e.ToString();
        }

        // IExternallyEditable 递归
        if (value is IExternallyEditable editable)
        {
            return editable.WriteSnapshot().ToJsonObject();
        }

        // 集合递归
        if (value is IEnumerable enumerable and not string)
        {
            var array = new JsonArray();
            foreach (var element in enumerable)
            {
                array.Add(ToJsonNodeForObject(element));
            }
            return array;
        }

        // 其他类型：System.Text.Json 序列化为 JsonNode
        var serialized = JsonSerializer.Serialize(value, value.GetType());
        return JsonNode.Parse(serialized);
    }

    private static JsonNode? ToJsonNodeForObject(object? element)
    {
        if (element is null) return null;

        switch (element)
        {
            case string s: return s;
            case int i: return i;
            case long l: return l;
            case bool b: return b;
            case double d: return d;
            case float f: return f;
            case decimal dec: return dec;
            case DateTime dt: return dt.ToString("O");
            case DateTimeOffset dto: return dto.ToString("O");
            case Guid g: return g.ToString();
            case Enum e: return e.ToString();
            case IExternallyEditable editable:
                return editable.WriteSnapshot().ToJsonObject();
        }

        var serialized = JsonSerializer.Serialize(element, element.GetType());
        return JsonNode.Parse(serialized);
    }
}
