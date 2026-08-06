using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orange.Ams.Tools;

/// <summary>
/// 历史参数截断工具--对工具调用参数 JSON 递归截断字符串值。
/// 解析 JSON -> 递归每个 string 叶子：长度 > 2L 时保留首尾各 L 字符、中间标注省略量 -> 重组为合法 JSON。
/// 原始记录保留全文，截断仅作用于上下文构建副本。
/// </summary>
public static class ArgumentTruncator
{
    /// <summary>
    /// 递归截断参数 JSON 中的字符串值。
    /// </summary>
    /// <param name="argumentsJson">工具调用参数 JSON。</param>
    /// <param name="limit">截断长度 L（头尾各取 L 字符）；<=0 时原样返回。</param>
    /// <returns>截断后的合法 JSON；解析失败时原样返回（防御，不阻断上下文构建）。</returns>
    public static string Truncate(string argumentsJson, int limit)
    {
        if (limit <= 0 || string.IsNullOrEmpty(argumentsJson))
            return argumentsJson;

        try
        {
            var node = JsonNode.Parse(argumentsJson);
            if (node is null)
                return argumentsJson;

            TruncateNode(node, limit);
            return node.ToJsonString();
        }
        catch
        {
            // 防御：非法 JSON 原样返回，不阻断上下文构建
            return argumentsJson;
        }
    }

    private static void TruncateNode(JsonNode node, int limit)
    {
        if (node is JsonObject obj)
        {
            // ToArray 快照：避免遍历时深层替换影响枚举
            foreach (var kv in obj.ToArray())
            {
                if (kv.Value is not null)
                    TruncateNode(kv.Value, limit);
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr.ToArray())
            {
                if (item is not null)
                    TruncateNode(item, limit);
            }
        }
        else if (node is JsonValue val)
        {
            var element = val.GetValue<JsonElement>();
            if (element.ValueKind == JsonValueKind.String)
            {
                var str = element.GetString();
                if (str is not null && str.Length > 2 * limit)
                {
                    var omitted = str.Length - 2 * limit;
                    var truncated = str.Substring(0, limit)
                        + $"[框架对你看见的工具调用记录进行了自动压缩，这不是你工具调用的原文，省略了 {omitted} 字]"
                        + str.Substring(str.Length - limit);
                    node.ReplaceWith(JsonValue.Create(truncated));
                }
            }
        }
    }
}
