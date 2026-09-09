using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 网页正文提取器--将 HTML 转为纯文本正文。
/// 策略：容器优先（&lt;article&gt;/&lt;main&gt;/常见正文容器）→ 密度评分选主文本块 → 噪音节点剔除。
/// 不依赖任何第三方正文提取服务，纯本地实现。
/// </summary>
public static partial class PageContentExtractor
{
    // 需要剔除的噪音节点（导航/页脚/侧栏/脚本/样式/广告/表单/内嵌框架）
    private static readonly string[] NoiseXPaths =
    [
        "//script", "//style", "//noscript", "//template",
        "//nav", "//header", "//footer", "//aside",
        "//form", "//iframe", "//svg", "//canvas", "//video", "//audio",
        "//ins", // 广告插入
        "//*[@role='navigation']", "//*[@role='banner']", "//*[@role='contentinfo']",
    ];

    // 正文容器特征（class/id 关键词）
    private static readonly string[] ContainerHints =
    [
        "article", "content", "article-content", "post-content",
        "entry-content", "main-content", "page-content", "article-body",
        "news-content", "detail", "story", "body-content",
    ];

    // 明确是噪音的 class/id 关键词
    private static readonly string[] NoiseHints =
    [
        "nav", "menu", "sidebar", "footer", "header", "breadcrumb",
        "comment", "advert", "related", "recommend", "share", "toolbar",
        "pagination", "copyright", "topbar", "login",
    ];

    /// <summary>从 HTML 提取 &lt;title&gt; 文本（已解码、去空白）。无 title 或解析失败返回空字符串。</summary>
    public static string ExtractTitle(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return "";

        var doc = new HtmlDocument();
        try
        {
            doc.LoadHtml(html);
        }
        catch
        {
            return "";
        }

        var titleNode = doc.DocumentNode.SelectSingleNode("//title");
        return string.IsNullOrWhiteSpace(titleNode?.InnerText)
            ? ""
            : Regex_Whitespace().Replace(titleNode.InnerText, " ").Trim();
    }

    /// <summary>从 HTML 提取正文纯文本。失败或无可提取内容返回空字符串。</summary>
    public static string Extract(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return "";

        var doc = new HtmlDocument();
        try
        {
            doc.LoadHtml(html);
        }
        catch
        {
            return "";
        }

        // 无 body 时整树处理
        var root = doc.DocumentNode.SelectSingleNode("//body") ?? doc.DocumentNode;

        // 1. 剔除噪音节点
        RemoveNoise(root);

        // 2. 容器优先：找语义化正文容器
        var container = FindSemanticContainer(root);
        if (container is null)
        {
            // 3. 密度评分：从候选块中选主文本块
            container = SelectByDensity(root);
        }

        var text = container is null ? root.InnerText : container.InnerText;
        return NormalizeText(text);
    }

    /// <summary>剔除噪音节点。</summary>
    private static void RemoveNoise(HtmlNode root)
    {
        foreach (var xpath in NoiseXPaths)
        {
            foreach (var node in root.SelectNodes(xpath) ?? Enumerable.Empty<HtmlNode>())
            {
                node.Remove();
            }
        }
    }

    /// <summary>
    /// 容器优先：优先 &lt;article&gt;/&lt;main&gt;，其次按 class/id 特征匹配正文容器。
    /// 若命中多个，返回文本最长的。
    /// </summary>
    private static HtmlNode? FindSemanticContainer(HtmlNode root)
    {
        // 语义标签优先
        var semantic = root.SelectSingleNode("//article") ?? root.SelectSingleNode("//main");
        if (semantic is not null)
            return semantic;

        // class/id 特征匹配
        HtmlNode? best = null;
        var bestLen = 0;
        foreach (var hint in ContainerHints)
        {
            foreach (var node in root.SelectNodes($"//*[contains(@class, '{hint}') or contains(@id, '{hint}')]") ?? Enumerable.Empty<HtmlNode>())
            {
                // 跳过明显噪音容器
                if (HasNoiseHint(node))
                    continue;
                // 优先精确语义 id，其次文本长度
                var len = node.InnerText.Length;
                var isExact = node.GetAttributeValue("id", "")?.Equals(hint, StringComparison.OrdinalIgnoreCase) == true
                    || node.GetAttributeValue("class", "")?.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Any(c => c.Equals(hint, StringComparison.OrdinalIgnoreCase)) == true;
                if (isExact)
                    return node;
                if (len > bestLen)
                {
                    bestLen = len;
                    best = node;
                }
            }
        }
        return best;
    }

    /// <summary>密度评分：对候选块（div/p/section/td 等）计算文本密度，选文本密度最高的。</summary>
    private static HtmlNode? SelectByDensity(HtmlNode root)
    {
        HtmlNode? best = null;
        double bestScore = 0;
        const int minTextLength = 150;

        foreach (var node in root.SelectNodes("//div | //section | //p") ?? Enumerable.Empty<HtmlNode>())
        {
            if (HasNoiseHint(node))
                continue;

            var text = node.InnerText;
            if (text.Length < minTextLength)
                continue;

            // 密度 = 文本字符数 / 节点子树规模（标签数+文本长度开方，防过度惩罚大容器）
            var score = text.Length / (1 + Math.Sqrt(CountDescendantTags(node)));
            if (score > bestScore)
            {
                bestScore = score;
                best = node;
            }
        }
        return best;
    }

    /// <summary>判断节点是否命中噪音 class/id 特征。</summary>
    private static bool HasNoiseHint(HtmlNode node)
    {
        var id = node.GetAttributeValue("id", "");
        var cls = node.GetAttributeValue("class", "");
        foreach (var hint in NoiseHints)
        {
            if (id.Contains(hint, StringComparison.OrdinalIgnoreCase))
                return true;
            if (cls.Contains(hint, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static int CountDescendantTags(HtmlNode node)
    {
        var count = 0;
        foreach (var _ in node.Descendants())
            count++;
        return count;
    }

    /// <summary>规范化文本：去实体、压缩空白、保留段落换行。</summary>
    private static string NormalizeText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";

        var sb = new StringBuilder(text.Length);
        var lines = text.Replace("\r", "").Split('\n');
        foreach (var line in lines)
        {
            var trimmed = Regex_Whitespace().Replace(line, " ").Trim();
            if (trimmed.Length > 0)
                sb.AppendLine(trimmed);
        }
        var result = sb.ToString().Trim();
        // 压缩连续空行
        return Regex_BlankLines().Replace(result, "\n");
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Regex_Whitespace();

    [GeneratedRegex(@"(\r?\n){3,}")]
    private static partial Regex Regex_BlankLines();
}
