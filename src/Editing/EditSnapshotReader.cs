using System.Collections;
using System.Text.Json.Nodes;
using System.Text.Json;

namespace Orange.Ams.Editing;

/// <summary>
/// 编辑快照读取器--模块在 <see cref="IExternallyEditable.ApplySnapshot"/> 中通过此对象读取并应用新数据。
/// 与 <see cref="Orange.Ams.Serialization.ArchiveReader"/> 完全分离（编辑专用，构造 public 接受 JsonObject）。
/// 提供泛型 <see cref="Read{T}"/> 自动按类型分发读取，嵌套对象自动递归。
/// 通用编辑策略可经 <see cref="GetTopLevelKeys"/> / <see cref="GetJsonValue"/> 遍历顶层字段生成表单。
/// </summary>
public sealed class EditSnapshotReader
{
    private readonly JsonObject _obj;

    /// <summary>从 JsonObject 构造读取器（public，与 ArchiveReader 的 internal 构造不同）。</summary>
    public EditSnapshotReader(JsonObject obj) => _obj = obj ?? throw new ArgumentNullException(nameof(obj));

    /// <summary>读取类型名字段（__type），供策略注册表匹配。不存在返回 null。</summary>
    public string? ReadType()
        => _obj.TryGetPropertyValue("__type", out var n) && n is not null ? n.GetValue<string>() : null;

    /// <summary>判断字段是否存在（通用策略遍历用）。</summary>
    public bool HasKey(string key) => _obj.ContainsKey(key);

    /// <summary>返回顶层所有键名（含 __type，通用策略表单生成用）。</summary>
    public IReadOnlyList<string> GetTopLevelKeys()
    {
        var keys = new List<string>(_obj.Count);
        foreach (var (key, _) in _obj)
            keys.Add(key);
        return keys;
    }

    /// <summary>返回原始 JsonNode（通用策略按类型渲染用）。不存在返回 null。</summary>
    public JsonNode? GetJsonValue(string key)
        => _obj.TryGetPropertyValue(key, out var n) ? n : null;

    /// <summary>
    /// 泛型读取，按 T 类型分发：
    /// - 基本类型（string/int/bool/double/DateTime/Guid/enum）从 JsonValue 转换。
    /// - 实现 <see cref="IExternallyEditable"/> 的类型取子 JsonObject，反射创建实例 + ApplySnapshot 递归。
    /// - List&lt;U&gt; 集合取 JsonArray，遍历元素递归读取构建列表。
    /// </summary>
    public T Read<T>(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!_obj.TryGetPropertyValue(key, out var node) || node is null)
            return default!;

        return (T)ReadValue(typeof(T), node)!;
    }

    private static object? ReadValue(Type type, JsonNode node)
    {
        if (node is null) return null;

        // 基本类型
        if (type == typeof(string)) return node.GetValue<string>();
        if (type == typeof(int)) return node.GetValue<int>();
        if (type == typeof(long)) return node.GetValue<long>();
        if (type == typeof(bool)) return node.GetValue<bool>();
        if (type == typeof(double)) return node.GetValue<double>();
        if (type == typeof(float)) return node.GetValue<float>();
        if (type == typeof(decimal)) return node.GetValue<decimal>();
        if (type == typeof(DateTime)) return DateTime.Parse(node.GetValue<string>(), null, System.Globalization.DateTimeStyles.RoundtripKind);
        if (type == typeof(DateTimeOffset)) return DateTimeOffset.Parse(node.GetValue<string>(), null, System.Globalization.DateTimeStyles.RoundtripKind);
        if (type == typeof(Guid) && node is JsonValue v && v.TryGetValue<string>(out var gs))
            return Guid.Parse(gs);
        if (type.IsEnum)
        {
            var es = node.GetValue<string>();
            return Enum.Parse(type, es);
        }

        // IExternallyEditable 递归
        if (typeof(IExternallyEditable).IsAssignableFrom(type))
        {
            if (node is not JsonObject jo)
                return null;
            var instance = (IExternallyEditable)Activator.CreateInstance(type)!;
            instance.ApplySnapshot(new EditSnapshotReader(jo));
            return instance;
        }

        // List<U> 集合递归
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
        {
            if (node is not JsonArray arr)
                return null;
            var elementType = type.GetGenericArguments()[0];
            var list = (IList)Activator.CreateInstance(type)!;
            foreach (var element in arr)
            {
                list.Add(ReadValue(elementType, element!));
            }
            return list;
        }

        // 其他类型：System.Text.Json 反序列化
        return node.Deserialize(type);
    }
}
