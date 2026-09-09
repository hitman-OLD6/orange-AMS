using System.Text;
using System.Web;
using HtmlAgilityPack;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 必应（cn.bing.com）搜索结果页解析器--从 <c>https://cn.bing.com/search?q=</c> 的 HTML 中解析结果列表。
/// 每条结果含 title / url / snippet，engine 固定为 "bing"。
/// URL 优先解析跳转链接（/ck/a）中的真实地址，失败保留原链接。
/// </summary>
public static class BingSearchParser
{
    /// <summary>必应返回安全验证页时页面中出现的特征文本。</summary>
    public static readonly string[] AntiBotSignals =
    [
        "captcha",
        "请输入验证码",
        "验证码",
        "unusual traffic",
    ];

    /// <summary>判断 HTML 是否为必应反爬验证页。</summary>
    public static bool IsAntiBotPage(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return false;
        return AntiBotSignals.Any(html.Contains);
    }

    /// <summary>
    /// 解析必应搜索结果页 HTML。返回结果列表（title/url/snippet，engine="bing"）。
    /// 解析不到任何结果时返回空列表。
    /// </summary>
    public static List<WebSearchResult> Parse(string html)
    {
        var results = new List<WebSearchResult>();
        if (string.IsNullOrWhiteSpace(html))
            return results;

        var doc = new HtmlDocument();
        try
        {
            doc.LoadHtml(html);
        }
        catch
        {
            return results;
        }

        // 必应 PC 端结果位于 li.b_algo（部分场景 b_algo 后有额外 class）
        var items = doc.DocumentNode.SelectNodes("//li[contains(@class, 'b_algo')]");
        if (items is null)
            return results;

        foreach (var item in items)
        {
            var titleNode = item.SelectSingleNode(".//h2");
            var linkNode = titleNode?.SelectSingleNode(".//a");
            if (titleNode is null || linkNode is null)
                continue;

            var title = HttpUtility.HtmlDecode(titleNode.InnerText).Trim();
            if (title.Length == 0)
                continue;

            var url = ResolveUrl(linkNode.GetAttributeValue("href", ""));
            if (url.Length == 0)
                continue;

            var snippet = ExtractSnippet(item);
            results.Add(new WebSearchResult(title, url, snippet, "bing"));
        }

        return results;
    }

    /// <summary>解析结果链接：必应跳转链接(/ck/a)解码 u 参数得到真实 URL；普通链接直接使用；失败保留原链接。</summary>
    private static string ResolveUrl(string href)
    {
        if (string.IsNullOrWhiteSpace(href))
            return "";

        var decoded = HttpUtility.HtmlDecode(href);

        // 必应跳转链接：https://www.bing.com/ck/a?...&u=<base64url>
        if (decoded.Contains("bing.com/ck/a", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(decoded);
            var query = HttpUtility.ParseQueryString(uri.Query);
            var u = query["u"];
            if (!string.IsNullOrWhiteSpace(u))
            {
                try
                {
                    var real = DecodeBase64Url(u);
                    if (Uri.TryCreate(real, UriKind.Absolute, out _))
                        return real;
                }
                catch
                {
                    // 解码失败，保留原链接
                }
            }
        }

        return decoded;
    }

    /// <summary>解码 base64url 字符串为 UTF-8 文本。</summary>
    private static string DecodeBase64Url(string value)
    {
        var normalized = value.Replace('-', '+').Replace('_', '/');
        switch (normalized.Length % 4)
        {
            case 2: normalized += "=="; break;
            case 3: normalized += "="; break;
        }
        var bytes = Convert.FromBase64String(normalized);
        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>提取结果摘要：优先 .b_caption p，其次条目标题外的段落/文本。</summary>
    private static string ExtractSnippet(HtmlNode item)
    {
        var caption = item.SelectSingleNode(".//div[contains(@class, 'b_caption')]");
        var abstractNode = caption?.SelectSingleNode(".//p")
            ?? item.SelectSingleNode(".//p");
        var raw = abstractNode?.InnerText ?? "";

        if (string.IsNullOrWhiteSpace(raw))
        {
            // 回退：取条目内除标题外的文本
            var clone = item.Clone();
            clone.SelectSingleNode(".//h2")?.Remove();
            raw = clone.InnerText;
        }

        var text = HttpUtility.HtmlDecode(raw)
            .Replace("\r", " ")
            .Replace("\n", " ")
            .Trim();
        return Regex_Whitespace.Replace(text, " ").Trim();
    }

    private static readonly System.Text.RegularExpressions.Regex Regex_Whitespace =
        new(@"\s+", System.Text.RegularExpressions.RegexOptions.Compiled);
}
