using System.Text;
using Orange.Ams.Tools.BuiltIn;
using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// WebTools 解析单元测试--百度结果页解析与网页正文提取（本地 HTML 样例，不联网）。
/// </summary>
public class WebToolsParsingTests
{
    // ── BaiduSearchParser：结果页解析 ─────────────────────────

    [Fact]
    public void BaiduParse_ExtractsResults()
    {
        var html = """
            <html><body>
            <div id="content_left">
              <div class="c-container">
                <h3 class="t"><a href="https://example.com/page1">测试标题一</a></h3>
                <div class="c-abstract">这是第一条结果的摘要内容，用于测试。</div>
              </div>
              <div class="c-container">
                <h3 class="t"><a href="https://example.com/page2">测试标题二</a></h3>
                <div class="c-abstract">这是第二条结果的摘要内容。</div>
              </div>
            </div>
            </body></html>
            """;

        var results = BaiduSearchParser.Parse(html);

        Assert.Equal(2, results.Count);
        Assert.Equal("测试标题一", results[0].Title);
        Assert.Equal("https://example.com/page1", results[0].Url);
        Assert.Contains("第一条结果的摘要", results[0].Snippet);
        Assert.Equal("baidu", results[0].Engine);
        Assert.Equal("测试标题二", results[1].Title);
        Assert.Equal("https://example.com/page2", results[1].Url);
        Assert.Equal("baidu", results[1].Engine);
    }

    [Fact]
    public void BaiduParse_ResolvesRedirectUrl()
    {
        // 百度跳转链接：/link?url=<url-encoded> 应解析出真实 URL
        var html = """
            <html><body>
            <div id="content_left">
              <div class="c-container">
                <h3 class="t"><a href="/link?url=https%3A%2F%2Frealsite.com%2Fdoc%3Fid%3D1&amp;wd=test&amp;eqid=abc">跳转结果</a></h3>
                <div class="c-abstract">这是一条跳转链接的结果。</div>
              </div>
            </div>
            </body></html>
            """;

        var results = BaiduSearchParser.Parse(html);

        Assert.Single(results);
        Assert.Equal("https://realsite.com/doc?id=1", results[0].Url);
    }

    [Fact]
    public void BaiduParse_KeepsRedirectUrl_WhenUnresolvable()
    {
        // 无法解析出真实 URL 时保留百度跳转链接
        var html = """
            <html><body>
            <div id="content_left">
              <div class="c-container">
                <h3 class="t"><a href="/link?wd=test">跳转结果</a></h3>
                <div class="c-abstract">无法解析真实 URL 的结果。</div>
              </div>
            </div>
            </body></html>
            """;

        var results = BaiduSearchParser.Parse(html);

        Assert.Single(results);
        Assert.StartsWith("https://www.baidu.com/link?", results[0].Url);
    }

    [Fact]
    public void BaiduParse_EmptyPage_ReturnsEmpty()
    {
        Assert.Empty(BaiduSearchParser.Parse(""));
        Assert.Empty(BaiduSearchParser.Parse("<html><body>no results</body></html>"));
    }

    [Fact]
    public void BaiduParse_DetectsAntiBotPage()
    {
        Assert.True(BaiduSearchParser.IsAntiBotPage("<html>百度安全验证</html>"));
        Assert.True(BaiduSearchParser.IsAntiBotPage("<html>请输入验证码</html>"));
        Assert.True(BaiduSearchParser.IsAntiBotPage("<html>网络不给力</html>"));
        Assert.False(BaiduSearchParser.IsAntiBotPage("<html>normal search result</html>"));
        Assert.False(BaiduSearchParser.IsAntiBotPage(""));
    }

    // ── PageContentExtractor：正文提取 ─────────────────────────

    [Fact]
    public void Extract_PrefersArticleContainer()
    {
        var html = """
            <html>
            <head><script>var x = 1;</script></head>
            <body>
              <nav>导航菜单 首页 关于</nav>
              <header>站点头部</header>
              <article>
                <h1>文章标题</h1>
                <p>这是正文第一段，包含核心内容信息。</p>
                <p>这是正文第二段，继续阐述主题细节。</p>
              </article>
              <aside>侧边栏广告内容</aside>
              <footer>版权信息</footer>
            </body>
            </html>
            """;

        var text = PageContentExtractor.Extract(html);

        Assert.Contains("文章标题", text);
        Assert.Contains("正文第一段", text);
        Assert.Contains("正文第二段", text);
        // 噪音节点内容不应出现在正文中
        Assert.DoesNotContain("导航菜单", text);
        Assert.DoesNotContain("侧边栏", text);
        Assert.DoesNotContain("版权信息", text);
    }

    [Fact]
    public void Extract_RemovesScriptAndStyle()
    {
        var html = """
            <html><body>
            <div id="content">
              <script>alert('x');</script>
              <style>.css { color: red; }</style>
              <p>可见的正文内容。</p>
            </div>
            </body></html>
            """;

        var text = PageContentExtractor.Extract(html);

        Assert.Contains("可见的正文内容", text);
        Assert.DoesNotContain("alert", text);
        Assert.DoesNotContain(".css", text);
    }

    [Fact]
    public void Extract_DensityScoring_FallsBack()
    {
        // 无语义容器时按文本密度选主文本块
        var html = """
            <html><body>
            <div class="menu"><a>链接1</a><a>链接2</a><a>链接3</a><a>链接4</a></div>
            <div class="main">
              <p>主体内容的第一句话，包含大量有效信息，描述具体细节。</p>
              <p>主体内容的第二句话，继续提供详细说明和背景知识。</p>
            </div>
            </body></html>
            """;

        var text = PageContentExtractor.Extract(html);

        Assert.Contains("主体内容的第一句话", text);
        Assert.Contains("主体内容的第二句话", text);
    }

    [Fact]
    public void Extract_EmptyInput_ReturnsEmpty()
    {
        Assert.Equal("", PageContentExtractor.Extract(""));
        Assert.Equal("", PageContentExtractor.Extract(null!));
    }

    // ── PageContentExtractor：title 提取 ───────────────────────

    [Fact]
    public void ExtractTitle_ReturnsTitleText()
    {
        var html = """
            <html><head>
              <title>  示例页面标题 - 官方网站 </title>
            </head><body><p>正文</p></body></html>
            """;

        var title = PageContentExtractor.ExtractTitle(html);

        Assert.Equal("示例页面标题 - 官方网站", title);
    }

    [Fact]
    public void ExtractTitle_NoTitle_ReturnsEmpty()
    {
        Assert.Equal("", PageContentExtractor.ExtractTitle("<html><body><p>no title</p></body></html>"));
        Assert.Equal("", PageContentExtractor.ExtractTitle(""));
        Assert.Equal("", PageContentExtractor.ExtractTitle(null!));
    }

    // ── BingSearchParser：结果页解析 ─────────────────────────

    [Fact]
    public void BingParse_ExtractsResults()
    {
        var html = """
            <html><body>
            <ol id="b_results">
              <li class="b_algo">
                <h2><a href="https://example.org/page1">Bing 标题一</a></h2>
                <div class="b_caption"><p>这是必应第一条结果的摘要内容。</p></div>
              </li>
              <li class="b_algo">
                <h2><a href="https://example.org/page2">Bing 标题二</a></h2>
                <p class="b_lineclamp2">这是必应第二条结果的摘要内容。</p>
              </li>
            </ol>
            </body></html>
            """;

        var results = BingSearchParser.Parse(html);

        Assert.Equal(2, results.Count);
        Assert.Equal("Bing 标题一", results[0].Title);
        Assert.Equal("https://example.org/page1", results[0].Url);
        Assert.Contains("第一条结果的摘要", results[0].Snippet);
        Assert.Equal("bing", results[0].Engine);
        Assert.Equal("Bing 标题二", results[1].Title);
        Assert.Equal("https://example.org/page2", results[1].Url);
        Assert.Equal("bing", results[1].Engine);
    }

    [Fact]
    public void BingParse_ResolvesCkRedirectUrl()
    {
        // 必应跳转链接 /ck/a 的 u 参数是 base64url 编码的真实 URL
        var real = "https://realsite.com/doc?id=1";
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(real))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var html = $"""
            <html><body>
            <ol id="b_results">
              <li class="b_algo">
                <h2><a href="https://www.bing.com/ck/a?!&&p=abc&u={encoded}&ntb=1">跳转结果</a></h2>
                <p>摘要内容。</p>
              </li>
            </ol>
            </body></html>
            """;

        var results = BingSearchParser.Parse(html);

        Assert.Single(results);
        Assert.Equal("https://realsite.com/doc?id=1", results[0].Url);
    }

    [Fact]
    public void BingParse_EmptyPage_ReturnsEmpty()
    {
        Assert.Empty(BingSearchParser.Parse(""));
        Assert.Empty(BingSearchParser.Parse("<html><body>no results</body></html>"));
    }

    [Fact]
    public void BingParse_DetectsAntiBotPage()
    {
        Assert.True(BingSearchParser.IsAntiBotPage("<html>captcha</html>"));
        Assert.True(BingSearchParser.IsAntiBotPage("<html>请输入验证码</html>"));
        Assert.True(BingSearchParser.IsAntiBotPage("<html>unusual traffic</html>"));
        Assert.False(BingSearchParser.IsAntiBotPage("<html>normal search result</html>"));
        Assert.False(BingSearchParser.IsAntiBotPage(""));
    }
}
