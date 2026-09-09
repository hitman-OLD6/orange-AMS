using System.Text;

namespace Orange.Ams;

/// <summary>
/// 反思模式注入包装辅助——统一 `======` 隔断 + XML 风格标签块。
/// 反思模式下所有工作流程类注入（提示词片段 / 反思对象 / skill / 委托块）统一经此包装，
/// 防止多个工作流程在上下文中互相冲突导致 agent 效率下降。
/// 非反思模式注入不使用本辅助。
/// 注意：统一使用 LF（\n）行尾，与现有反思包装（prompt-fragment）一致，跨平台稳定。
/// </summary>
public static class ReflectionWrapping
{
    /// <summary>
    /// 构建反思模式包装文本：`======` 首尾各一行隔断 + XML 风格标签块（&lt;tag attr=".."&gt;...&lt;/tag&gt;）。
    /// </summary>
    /// <param name="tagName">标签名（如 prompt-fragment / skill / delegation）。</param>
    /// <param name="attrs">标签属性（id/version/path/editable 等），可为 null。</param>
    /// <param name="content">被包装的内容。</param>
    public static string Wrap(string tagName, IReadOnlyDictionary<string, string>? attrs, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tagName);

        var sb = new StringBuilder();
        sb.Append("======\n");
        sb.Append('<').Append(tagName);
        if (attrs is not null)
        {
            foreach (var kv in attrs)
            {
                sb.Append(' ').Append(kv.Key).Append("=\"").Append(kv.Value).Append('"');
            }
        }
        sb.Append(">\n");
        sb.Append(content).Append('\n');
        sb.Append("</").Append(tagName).Append(">\n");
        sb.Append("======\n");
        return sb.ToString();
    }
}
