using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orange.Ams.Serialization;

/// <summary>
/// 工具结果键名剥离 helper。
/// 接受 JSON 数组，将其中结构一致（顶层键名集合相同 + 对应键值类型一致）的对象抽离键名并合并为
/// <c>{"keys": [...], "values": [...]}</c> 大对象，减少工具返回结果中重复键名占用的文本量。
/// </summary>
/// <remarks>
/// 规则：
/// - 仅处理顶层数组中的 JsonObject，裸字段/数组/未达 5 个的对象/其他结构对象保持原样。
/// - 同结构对象数量 ≥5 即合并，该组全部对象合并进 values（不截断为恰好 5 个）。
/// - 字段数 ≤4：全部键名剥离，values 元素 = 按 keys 顺序排列的纯值数组。
/// - 字段数 &gt;4：只剥离最长的 3 个键名（按 String.Length 字符数，并列按出现顺序取前 N 个）。
///   被剥离键名前置到 keys 数组开头，与元素开头的 3 个单值一一对应；其余键名按第一个对象键序排列。
///   元素 = 被剥离键名的单值放开头 + 其余键值对 JsonObject 放末尾。
/// - 值类型一致性按 JSON 六类（bool/number/string/null/object/array，True/False 归一为 bool）区分，
///   不递归比较嵌套内容。
/// - 无合并场景下原样返回输入数组（幂等）。
/// </remarks>
internal static class KeyStripper
{
    /// <summary>剥离阈值：同结构对象至少多少个才合并。</summary>
    private const int MinMergeCount = 5;

    /// <summary>部分剥离时剥离的最长键名数量。</summary>
    private const int PartialStripCount = 3;

    /// <summary>全部剥离的最大字段数。</summary>
    private const int FullStripMaxFields = 4;

    /// <summary>
    /// 原地修改输入的 JSON 数组：将结构一致（≥5 个）的对象组合并为 <c>{"keys","values"}</c> 大对象，
    /// 大对象替换组内第一个对象的位置，删除组内其余对象；其余元素（裸字段/数组/未达标对象/其他结构）
    /// 保持原样。返回同一数组实例。
    /// </summary>
    public static JsonArray Strip(JsonArray array)
    {
        if (array is null) throw new ArgumentNullException(nameof(array));
        if (array.Count < MinMergeCount)
            return array;

        // 1. 结构签名分组（键名排序 + 各键值类型归一），记录组内每个对象在数组中的原始索引
        var groups = new Dictionary<string, List<(int Index, JsonObject Obj)>>();
        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is JsonObject obj)
            {
                var signature = BuildSignature(obj);
                if (!groups.TryGetValue(signature, out var list))
                {
                    list = new List<(int, JsonObject)>();
                    groups[signature] = list;
                }
                list.Add((i, obj));
            }
        }

        // 2. 分组索引（按原始索引正序），供合并定位
        var orderedGroups = new List<List<(int Index, JsonObject Obj)>>();
        foreach (var group in groups.Values)
        {
            if (group.Count >= MinMergeCount)
            {
                group.Sort((a, b) => a.Index.CompareTo(b.Index));
                orderedGroups.Add(group);
            }
        }

        // 3. 合并：大对象替换组内第一个对象位置，删除组内其余元素（逆序删除避免索引错乱）
        //    先收集要删除的索引，全部替换完成后统一删除
        var removals = new List<int>();
        foreach (var group in orderedGroups)
        {
            var first = group[0];
            var bigObject = BuildMergedObject(group.ConvertAll(g => g.Obj));
            array[first.Index] = bigObject;
            for (var k = 1; k < group.Count; k++)
                removals.Add(group[k].Index);
        }

        if (removals.Count > 0)
        {
            removals.Sort((a, b) => b.CompareTo(a)); // 逆序删除
            foreach (var index in removals)
                array.RemoveAt(index);
        }

        return array;
    }

    /// <summary>构建结构签名：键名字典序排序 + 各键值类型（bool 归一），`;` 连接。</summary>
    private static string BuildSignature(JsonObject obj)
    {
        var sb = new StringBuilder();
        foreach (var kv in obj.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            if (sb.Length > 0) sb.Append(';');
            sb.Append(kv.Key).Append('=').Append(GetValueKindName(kv.Value));
        }
        return sb.ToString();
    }

    /// <summary>获取节点值的 JSON 类型名（True/False 归一为 bool，null 节点为 null 类型）。</summary>
    private static string GetValueKindName(JsonNode? node)
    {
        if (node is null) return "null";
        return node.GetValueKind() switch
        {
            JsonValueKind.True or JsonValueKind.False => "bool",
            JsonValueKind.Number => "number",
            JsonValueKind.String => "string",
            JsonValueKind.Null => "null",
            JsonValueKind.Object => "object",
            JsonValueKind.Array => "array",
            _ => "unknown",
        };
    }

    /// <summary>构建合并大对象：keys = 全部键名（剥离规则见类注释），values = 组内对象剥离后的元素。</summary>
    private static JsonObject BuildMergedObject(List<JsonObject> groupObjects)
    {
        var first = groupObjects[0];
        var keyOrder = first.Select(kv => kv.Key).ToArray(); // 第一个对象的键序

        // keys 顺序：≤4 字段按第一个对象键序；>4 字段被剥离 3 键前置 + 其余键序
        var strippedKeys = keyOrder.Length > FullStripMaxFields
            ? SelectLongestKeys(keyOrder, PartialStripCount)
            : Array.Empty<string>();
        var keptKeys = keyOrder.Where(k => !strippedKeys.Contains(k)).ToArray();
        var allKeys = strippedKeys.Concat(keptKeys).ToArray();

        var keysArray = new JsonArray();
        foreach (var key in allKeys)
            keysArray.Add(key);

        var valuesArray = new JsonArray();
        foreach (var obj in groupObjects)
            valuesArray.Add(BuildValueElement(obj, allKeys, strippedKeys));

        return new JsonObject
        {
            ["keys"] = keysArray,
            ["values"] = valuesArray,
        };
    }

    /// <summary>
    /// 选择最长的 N 个键名：按 String.Length 字符数降序，并列时按在 keyOrder 中的出现顺序取前 N 个。
    /// </summary>
    private static string[] SelectLongestKeys(string[] keyOrder, int count)
    {
        return keyOrder
            .OrderByDescending(k => k.Length)   // 稳定排序：相同长度保持出现顺序
            .Take(count)
            .ToArray();
    }

    /// <summary>构建单个对象剥离后的元素。</summary>
    private static JsonNode BuildValueElement(JsonObject obj, string[] allKeys, string[] strippedKeys)
    {
        // ≤4 字段（strippedKeys 为空）：全部剥离，纯值数组按 keys 顺序
        if (strippedKeys.Length == 0)
        {
            var arr = new JsonArray();
            foreach (var key in allKeys)
                arr.Add(obj[key]?.DeepClone());
            return arr;
        }

        // >4 字段：被剥离键名的单值放开头（按 strippedKeys 顺序），其余键值对放末尾对象
        var element = new JsonArray();
        foreach (var key in strippedKeys)
            element.Add(obj[key]?.DeepClone());

        var rest = new JsonObject();
        foreach (var key in allKeys)
        {
            if (!strippedKeys.Contains(key))
                rest[key] = obj[key]?.DeepClone();
        }
        element.Add(rest);
        return element;
    }
}
