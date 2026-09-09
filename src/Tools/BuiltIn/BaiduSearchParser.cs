using System.Web;
using HtmlAgilityPack;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 百度搜索结果页解析器--从 <c>https://www.baidu.com/s?wd=</c> 的 HTML 中解析结果列表。
/// 每条结果含 title / url / snippet。URL 优先解析跳转链接中的真实地址，失败保留百度跳转链接。
/// </summary>
public static class BaiduSearchParser
{
    /// <summary>百度搜索返回安全验证页/降级页时页面中出现的特征文本。</summary>
    public static readonly string[] AntiBotSignals =
    [
        "百度安全验证",
        "请输入验证码",
        "wappass",
        "访问过于频繁",
        "百度安全中心",
        "网络不给力",
    ];

    /// <summary>判断 HTML 是否为百度反爬验证页。</summary>
    public static bool IsAntiBotPage(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return false;
        return AntiBotSignals.Any(html.Contains);
    }

    /// <summary>
    /// 解析百度搜索结果页 HTML。返回结果列表（title/url/snippet，engine="baidu"）。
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

        // 结果容器：百度 PC 端结果位于 #content_left 下的 div.c-container / div.result
        var container = doc.DocumentNode.SelectSingleNode("//div[@id='content_left']")
            ?? doc.DocumentNode;

        var candidates = new List<HtmlNode>();
        foreach (var node in container.SelectNodes("//div[contains(@class, 'c-container')]") ?? Enumerable.Empty<HtmlNode>())
            candidates.Add(node);
        if (candidates.Count == 0)
        {
            foreach (var node in container.SelectNodes("//div[contains(@class, 'result')]") ?? Enumerable.Empty<HtmlNode>())
                candidates.Add(node);
        }

        foreach (var item in candidates)
        {
            var titleNode = item.SelectSingleNode(".//h3");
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
            results.Add(new WebSearchResult(title, url, snippet, "baidu"));
        }

        return results;
    }

    /// <summary>解析结果链接：跳转链接(/link?url=...)解析真实 URL；普通链接直接使用；解析失败保留跳转链接。</summary>
    private static string ResolveUrl(string href)
    {
        if (string.IsNullOrWhiteSpace(href))
            return "";

        var decoded = HttpUtility.HtmlDecode(href);

        // 百度跳转链接（相对 /link?url= 或绝对 https://www.baidu.com/link?url=）
        if (decoded.StartsWith("/link?", StringComparison.OrdinalIgnoreCase)
            || decoded.Contains("baidu.com/link?", StringComparison.OrdinalIgnoreCase))
        {
            var absolute = decoded.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? new Uri(decoded)
                : new Uri("https://www.baidu.com" + decoded);
            var query = HttpUtility.ParseQueryString(absolute.Query);
            var real = query["url"];
            if (!string.IsNullOrWhiteSpace(real) && Uri.TryCreate(real, UriKind.Absolute, out _))
                return real;
            // 提取失败保留跳转链接
            return decoded.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? decoded
                : "https://www.baidu.com" + decoded;
        }

        // 直接 http(s) 链接
        if (decoded.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || decoded.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return decoded;

        // 相对路径：补全 baidu.com 域名
        if (decoded.StartsWith("/"))
            return "https://www.baidu.com" + decoded;

        return decoded;
    }

    /// <summary>提取结果摘要：优先 .c-abstract / .c-span-last 等摘要节点，否则取条目正文文本。</summary>
    private static string ExtractSnippet(HtmlNode item)
    {
        var abstractNode = item.SelectSingleNode(".//div[contains(@class, 'c-abstract')]")
            ?? item.SelectSingleNode(".//*[contains(@class, 'c-span-last')]")
            ?? item.SelectSingleNode(".//span[contains(@class, 'content-right')]");
        var raw = abstractNode?.InnerText ?? "";

        if (string.IsNullOrWhiteSpace(raw))
        {
            // 回退：取条目内除标题外的文本
            var clone = item.Clone();
            clone.SelectSingleNode(".//h3")?.Remove();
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
