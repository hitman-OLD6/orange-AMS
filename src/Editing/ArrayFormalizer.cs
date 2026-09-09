using System.Text.Json.Nodes;

namespace Orange.Ams.Editing;

/// <summary>
/// 表单化静态 helper（grill/ui-array-formalize）--解决数组向编辑快照暴露时
/// "全字段可被非法修改 vs 可变字段无法对齐原结构"的矛盾。
/// 方法一 <see cref="Formalize"/> 接受两个等长 JSON 数组（全字段数组 + 可变数组），
/// 各自施加[索引包装]后返回两个包装对象；方法二 <see cref="Deformalize"/> 按索引对齐
/// 合并回完整数组（供外部编辑逻辑保存时调用，ApplySnapshot 直接接触完整结果数组）。
/// 仅承载单层数组（元素必须为 JsonObject，嵌套数组由模块端自行展开）。
/// </summary>
public static class ArrayFormalizer
{
    /// <summary>索引包装的元素索引键。</summary>
    public const string IndexKey = "_index";

    /// <summary>索引包装的顶层索引数键。</summary>
    public const string CountKey = "_count";

    /// <summary>索引包装的元素列表键。</summary>
    public const string ItemsKey = "_items";

    /// <summary>
    /// 表单化：为两个等长数组的每个元素插入 <see cref="IndexKey"/>，并顶层记录 <see cref="CountKey"/>，
    /// 产出两个[索引包装]对象（全字段数组表单化 + 可变数组表单化）。
    /// 校验：等长；每元素均为 JsonObject（标量/嵌套数组无法携带索引，拒绝）。
    /// </summary>
    public static (JsonObject fullPacked, JsonObject mutablePacked) Formalize(JsonArray full, JsonArray mutable)
    {
        ArgumentNullException.ThrowIfNull(full);
        ArgumentNullException.ThrowIfNull(mutable);

        if (full.Count != mutable.Count)
            throw new ArgumentException($"表单化要求两个数组等长（full={full.Count}, mutable={mutable.Count}）");

        var fullPacked = Pack(full);
        var mutablePacked = Pack(mutable);
        return (fullPacked, mutablePacked);
    }

    /// <summary>
    /// 反表单化：按 <see cref="IndexKey"/> 对齐合并带索引的原数组包装 + 修改过的可变数组包装，
    /// 生成新的完整数组（去索引包装）。
    /// 遍历可变数组顺序：原项保留不可变字段、可变项字段覆盖；可变新增索引 → 新增项（仅可变字段）；
    /// 原数组有而可变缺失的索引 → 删除。
    /// </summary>
    public static JsonArray Deformalize(JsonObject fullPacked, JsonObject mutablePacked)
    {
        ArgumentNullException.ThrowIfNull(fullPacked);
        ArgumentNullException.ThrowIfNull(mutablePacked);

        var fullItems = GetItems(fullPacked);
        var mutableItems = GetItems(mutablePacked);

        // 原数组索引 -> 项 映射
        var fullByIndex = new Dictionary<int, JsonObject>();
        foreach (var item in fullItems)
        {
            if (item is not JsonObject jo || !TryGetIndex(jo, out var idx)) continue;
            fullByIndex[idx] = jo;
        }

        var result = new JsonArray();
        foreach (var item in mutableItems)
        {
            if (item is not JsonObject mutableItem)
                throw new ArgumentException("反表单化：可变数组元素必须是 JsonObject");

            if (!TryGetIndex(mutableItem, out var idx))
                throw new ArgumentException("反表单化：可变数组元素缺少 _index");

            if (fullByIndex.TryGetValue(idx, out var fullItem))
            {
                // 找到：以原项深拷贝为基底，可变项所有键覆盖（不可变字段保留、可变字段被覆盖）
                var merged = fullItem.DeepClone() as JsonObject ?? new JsonObject();
                foreach (var (key, value) in mutableItem)
                {
                    if (key == IndexKey) continue;
                    merged[key] = value?.DeepClone();
                }
                merged.Remove(IndexKey);
                result.Add(merged);
            }
            else
            {
                // 未找到：新增项（仅可变字段），去索引
                var clone = mutableItem.DeepClone() as JsonObject ?? new JsonObject();
                clone.Remove(IndexKey);
                result.Add(clone);
            }
        }
        return result;
    }

    /// <summary>判定 JsonObject 是否为[索引包装]（含 _count 且为数字、_items 且为数组，且首项含 _index）。</summary>
    public static bool IsIndexPacked(JsonObject? obj)
    {
        if (obj is null) return false;
        if (!obj.TryGetPropertyValue(CountKey, out var countNode) || countNode is not JsonValue countVal) return false;
        if (countVal.GetValueKind() != System.Text.Json.JsonValueKind.Number) return false;
        if (!obj.TryGetPropertyValue(ItemsKey, out var itemsNode) || itemsNode is not JsonArray items) return false;
        if (items.Count > 0 && items[0] is JsonObject first && !first.ContainsKey(IndexKey)) return false;
        return true;
    }

    /// <summary>从数组元素读 _index。</summary>
    public static bool TryGetIndex(JsonObject obj, out int index)
    {
        if (obj.TryGetPropertyValue(IndexKey, out var node) && node is JsonValue v && v.TryGetValue<int>(out var i))
        {
            index = i;
            return true;
        }
        index = -1;
        return false;
    }

    private static JsonObject Pack(JsonArray arr)
    {
        var items = new JsonArray();
        for (int i = 0; i < arr.Count; i++)
        {
            if (arr[i] is not JsonObject jo)
                throw new ArgumentException($"表单化要求数组元素均为 JsonObject（第 {i} 个元素不是）");
            var clone = jo.DeepClone() as JsonObject ?? new JsonObject();
            clone[IndexKey] = i;
            items.Add(clone);
        }
        return new JsonObject
        {
            [CountKey] = arr.Count,
            [ItemsKey] = items,
        };
    }

    private static JsonArray GetItems(JsonObject packed)
    {
        if (!packed.TryGetPropertyValue(ItemsKey, out var node) || node is not JsonArray items)
            throw new ArgumentException("不是有效的索引包装对象（缺 _items）");
        return items;
    }
}
