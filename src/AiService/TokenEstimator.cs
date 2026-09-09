using System.Text.Json;

using Orange.Ams.Tools;

namespace Orange.Ams.AiService;

/// <summary>
/// Token 估算器——基于字符数的启发式估算（不引入 tokenizer、不依赖服务商 usage）。
/// 用于 UI「上下文窗口占用量」统计。
/// 规则：CJK 字符（中日韩统一表意文字/假名/谚文）1 字 ≈ 1 token，其余每 4 字符 ≈ 1 token（向上取整）。
/// </summary>
public static class TokenEstimator
{
    /// <summary>估算单段文本的 token 量。空/空串返回 0。</summary>
    public static int EstimateTokens(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;

        var cjk = 0;
        var other = 0;
        foreach (var ch in text)
        {
            if (IsCjk(ch)) cjk++;
            else other++;
        }
        return cjk + (other + 3) / 4;
    }

    /// <summary>估算完整上下文（折叠后的 Messages + 工具 schema）的 token 量。</summary>
    public static int EstimateTokens(IReadOnlyList<Message> messages, IReadOnlyList<ToolFunction>? tools)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var total = 0;
        foreach (var m in messages)
        {
            foreach (var f in m.Fragments)
                total += EstimateTokens(f.Content);
            if (m.ReasoningContent is not null)
                total += EstimateTokens(m.ReasoningContent);
            if (m.ToolCalls is not null)
            {
                foreach (var tc in m.ToolCalls)
                    total += EstimateTokens(tc.FunctionName) + EstimateTokens(tc.ArgumentsJson);
            }
        }

        if (tools is not null)
        {
            foreach (var t in tools)
            {
                total += EstimateTokens(t.Name) + EstimateTokens(t.Description);
                if (t.FunctionSchema.ValueKind != JsonValueKind.Undefined)
                    total += EstimateTokens(t.FunctionSchema.GetRawText());
            }
        }

        return total;
    }

    /// <summary>判定字符是否为 CJK（中日韩）。</summary>
    private static bool IsCjk(char ch)
    {
        return ch is >= '\u4E00' and <= '\u9FFF'   // CJK 统一表意文字
            or >= '\u3400' and <= '\u4DBF'          // CJK 扩展 A
            or >= '\u3040' and <= '\u30FF'          // 日文假名
            or >= '\uAC00' and <= '\uD7AF'          // 韩文谚文
            or >= '\uF900' and <= '\uFAFF';         // CJK 兼容表意文字
    }
}
