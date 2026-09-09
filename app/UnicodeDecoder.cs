using System.Globalization;
using System.Text.RegularExpressions;

namespace Orange.Ams.App;

/// <summary>
/// Unicode 转码工具——将 JSON 字符串中的 \uXXXX 转义序列还原为实际字符。
/// 供 UI 层在展示工具调用参数/结果前调用，避免显示不可读的 \u 编码。
/// 对 null/空字符串安全（直接返回原值）。
/// </summary>
public static partial class UnicodeDecoder
{
    [GeneratedRegex(@"\\u([0-9a-fA-F]{4})")]
    private static partial Regex UnicodeEscapeRegex();

    /// <summary>
    /// 将字符串中所有 \uXXXX 转义序列替换为对应的 Unicode 字符。
    /// 非转义文本原样保留。
    /// </summary>
    public static string Decode(string? input)
    {
        if (string.IsNullOrEmpty(input)) return input ?? string.Empty;

        return UnicodeEscapeRegex().Replace(input, match =>
        {
            var hex = match.Groups[1].Value;
            return ((char)int.Parse(hex, NumberStyles.HexNumber)).ToString();
        });
    }
}
