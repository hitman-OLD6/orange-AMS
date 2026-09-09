using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Orange.Ams.Serialization;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 联网工具集，静态类。提供基于百度搜索引擎（必应兜底）的网页搜索、自建网页正文抓取与文件下载能力。
/// 不持有可持久化状态；可选代理由 OrangeApp.Initialize 从配置文件设置到静态属性 <see cref="WebProxy"/>。
/// 工具内异常捕获返回 <see cref="ToolResult"/> 错误（同 BasicTools 模式）。
/// 反爬对抗（温和档）：UA 池随机 + 浏览器指纹头 + 请求节流随机延时 + 重试 jitter +
/// 命中百度验证页自动换 UA 重试，仍失败切必应兜底。不做验证码识别/代理池等对抗。
/// </summary>
[ToolPackage("web")]
public static class WebTools
{
    /// <summary>可选 HTTP 代理地址（如 http://127.0.0.1:7890）。空字符串表示不启用代理。OrangeApp.Initialize 时从配置设置。</summary>
    public static string? WebProxy { get; set; }

    private const int MaxSnippetLength = 500;
    private const int MaxSearchResults = 10;
    private const int NetworkRetries = 2;        // 网络错误重试次数
    private const int AntiBotRetries = 1;        // 命中验证页后换 UA 重试次数
    private const int ThrottleDelayMinMs = 800;  // 请求前节流延时下限
    private const int ThrottleDelayMaxMs = 2000; // 请求前节流延时上限
    private const int RetryJitterMinMs = 1500;   // 重试间隔抖动下限
    private const int RetryJitterMaxMs = 3000;   // 重试间隔抖动上限

    private static HttpClient? _httpClient;

    /// <summary>共享 HttpClient（惰性初始化，携带可选代理与共享 CookieContainer；UA 等指纹头按请求动态设置）。</summary>
    private static HttpClient Client => _httpClient ??= CreateClient();

    /// <summary>浏览器 UA 指纹池：桌面 Chrome 122/124/126 + 移动端 Chrome（换端重试用）。Sec-CH-UA 与 UA 版本保持一致。</summary>
    private sealed record UserAgentProfile(string UserAgent, string SecChUa, string Platform, bool IsMobile);

    private static readonly UserAgentProfile[] UserAgentPool =
    [
        new("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Safari/537.36",
            "\"Not/A)Brand\";v=\"8\", \"Chromium\";v=\"122\", \"Google Chrome\";v=\"122\"", "Windows", false),
        new("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36",
            "\"Not/A)Brand\";v=\"8\", \"Chromium\";v=\"124\", \"Google Chrome\";v=\"124\"", "Windows", false),
        new("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36",
            "\"Not/A)Brand\";v=\"8\", \"Chromium\";v=\"126\", \"Google Chrome\";v=\"126\"", "Windows", false),
        new("Mozilla/5.0 (Linux; Android 13; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0.0.0 Mobile Safari/537.36",
            "\"Not/A)Brand\";v=\"8\", \"Chromium\";v=\"122\", \"Google Chrome\";v=\"122\"", "Android", true),
    ];

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            UseCookies = true,
            CookieContainer = new CookieContainer(),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        };
        if (!string.IsNullOrEmpty(WebProxy) && Uri.TryCreate(WebProxy, UriKind.Absolute, out var proxyUri))
        {
            handler.Proxy = new WebProxy(proxyUri);
            handler.UseProxy = true;
        }

        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
    }

    /// <summary>
    /// 联网搜索：抓取百度搜索结果页并解析（命中验证页自动换 UA 重试，仍失败切必应兜底）。
    /// 返回标题、URL、摘要与来源引擎（engine）列表；失败返回明确错误信息。
    /// </summary>
    [ToolFunction("联网搜索网页（百度为主、必应兜底）。返回结果列表，每条含 title、url、摘要（前 500 字）与来源 engine（baidu/bing）。")]
    public static async Task<object> WebSearch(
        [ToolParameter("搜索查询词")] string query,
        [ToolParameter("最大结果数，默认 5，最大 10")] int maxResults = 5,
        ToolCallContext context = null!,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(query))
                return ToolResult.Error(context.ToolCallId, "搜索关键词不能为空");

            if (maxResults < 1) maxResults = 1;
            if (maxResults > MaxSearchResults) maxResults = MaxSearchResults;

            var searchUrl = $"https://www.baidu.com/s?wd={Uri.EscapeDataString(query)}&rn=20&ie=utf-8";

            // 1. 百度主请求（随机 UA）
            var ua = PickRandomUa();
            var html = await SendGetAsync(searchUrl, ua, "https://www.baidu.com/", throttle: true, cancellationToken)
                .ConfigureAwait(false);

            if (html is null)
                return ToolResult.Error(context.ToolCallId, "百度搜索失败：无法获取搜索结果页（网络错误或超时）");

            if (BaiduSearchParser.IsAntiBotPage(html))
            {
                // 2. 命中验证页 → 换 UA（优先换端）重试百度
                var retryUa = PickAlternateUa(ua);
                for (var attempt = 0; attempt < AntiBotRetries && html is not null && BaiduSearchParser.IsAntiBotPage(html); attempt++)
                {
                    html = await SendGetAsync(searchUrl, retryUa, "https://www.baidu.com/", throttle: true, cancellationToken)
                        .ConfigureAwait(false);
                }
                if (html is not null && !BaiduSearchParser.IsAntiBotPage(html))
                    return BuildSearchResult(context, query, html, "baidu", maxResults);

                // 3. 仍验证页/失败 → 必应兜底
                var bingUrl = $"https://cn.bing.com/search?q={Uri.EscapeDataString(query)}";
                var bingHtml = await SendGetAsync(bingUrl, PickRandomUa(), "https://cn.bing.com/", throttle: true, cancellationToken)
                    .ConfigureAwait(false);
                if (bingHtml is null)
                    return ToolResult.Error(context.ToolCallId,
                        "百度返回安全验证页，且必应兜底失败（网络错误或超时）。请稍后重试，或更换搜索关键词。");
                if (BingSearchParser.IsAntiBotPage(bingHtml))
                    return ToolResult.Error(context.ToolCallId,
                        "百度返回安全验证页，且必应也触发安全验证。请稍后重试，或更换搜索关键词。");
                return BuildSearchResult(context, query, bingHtml, "bing", maxResults);
            }

            return BuildSearchResult(context, query, html, "baidu", maxResults);
        }
        catch (OperationCanceledException)
        {
            throw; // 交给 ToolExecutionSystem 超时处理
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"联网搜索失败: {ex.Message}");
        }
    }

    /// <summary>按引擎解析结果页并构造统一返回结构（每条含 engine 字段）。解析为空返回明确错误。</summary>
    private static object BuildSearchResult(ToolCallContext context, string query, string html, string engine, int maxResults)
    {
        var parsed = engine == "bing"
            ? BingSearchParser.Parse(html)
            : BaiduSearchParser.Parse(html);
        var results = parsed.Take(maxResults).Select(r => (object)new Dictionary<string, object>
        {
            ["title"] = Truncate(r.Title, 200),
            ["url"] = r.Url,
            ["snippet"] = Truncate(r.Snippet, MaxSnippetLength),
            ["engine"] = r.Engine,
        }).ToList();

        if (results.Count == 0)
            return ToolResult.Error(context.ToolCallId,
                $"{engine} 搜索无结果：页面未解析到有效搜索结果。可能是关键词过窄或引擎返回了异常页面。");

        // 键名剥离：结构一致（≥5 个）的结果对象合并为 {keys, values} 大对象，减少重复键名占用的文本
        var resultsArray = JsonSerializer.SerializeToNode(results) as JsonArray;
        var stripped = KeyStripper.Strip(resultsArray!);
        return new { success = true, query, count = results.Count, results = stripped };
    }

    /// <summary>
    /// 抓取网页并将正文保存到本地文件（outputs/web/ 目录），返回文件路径。
    /// 不截断正文——agent 使用 OpenFileWindow 窗口化读取全文。
    /// </summary>
    [ToolFunction("抓取网页并保存正文到本地文件（outputs/web/ 目录），返回文件路径。正文全文落地无截断，用 OpenFileWindow 窗口化读取。")]
    public static async Task<object> FetchWebPage(
        [ToolParameter("目标网页 URL")] string url,
        ToolCallContext context = null!,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out _))
                return ToolResult.Error(context.ToolCallId, $"无效的 URL: {url}");

            var html = await SendGetAsync(url, PickRandomUa(), referer: null, throttle: false, cancellationToken)
                .ConfigureAwait(false);
            if (html is null)
                return ToolResult.Error(context.ToolCallId, $"抓取失败：无法访问 {url}（网络错误或超时）");

            var title = PageContentExtractor.ExtractTitle(html);
            var text = PageContentExtractor.Extract(html);
            if (string.IsNullOrWhiteSpace(text))
                return ToolResult.Error(context.ToolCallId, $"抓取失败：{url} 未提取到有效正文（页面为空、纯脚本渲染或非 HTML 内容）");

            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var filePath = await SaveWebPageAsync(workspaceRoot, url, text, cancellationToken).ConfigureAwait(false);

            return new
            {
                success = true,
                url,
                path = filePath,
                title = string.IsNullOrWhiteSpace(title) ? null : title,
                length = Encoding.UTF8.GetByteCount(text),
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"抓取网页失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 下载文件：从指定 URL 下载内容并保存到工作区文件。
    /// 适用于下载网页正文、数据文件、附件等，保存后可后续用文件窗口读取。
    /// 下载大小限制 50MB。
    /// </summary>
    [ToolFunction("从 URL 下载文件保存到工作区。支持网页、数据文件、附件等，大小上限 50MB。")]
    public static async Task<object> DownloadFile(
        [ToolParameter("要下载的 URL")] string url,
        [ToolParameter("保存路径（相对于工作区根目录）")] string targetPath,
        ToolCallContext context = null!,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
                return ToolResult.Error(context.ToolCallId, $"无效的 URL: {url}");

            if (string.IsNullOrWhiteSpace(targetPath))
                return ToolResult.Error(context.ToolCallId, "目标路径不能为空");

            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolved = ResolveDownloadPath(workspaceRoot, targetPath);
            RequireInsideWorkspace(workspaceRoot, resolved, targetPath);
            EnsureDownloadDirectory(resolved);

            using var downloadClient = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            downloadClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", PickRandomUa().UserAgent);
            using var resp = await downloadClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                var errBody = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return ToolResult.Error(context.ToolCallId, $"下载失败 (HTTP {(int)resp.StatusCode}): {Truncate(errBody, 300)}");
            }

            // 检查大小限制
            var contentLength = resp.Content.Headers.ContentLength;
            const long maxSize = 50 * 1024 * 1024; // 50 MB
            if (contentLength.HasValue && contentLength.Value > maxSize)
                return ToolResult.Error(context.ToolCallId, $"文件过大 ({contentLength.Value / 1024 / 1024}MB)，超出 50MB 限制");

            // 流式写入
            await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var fileStream = new FileStream(resolved, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: 81920, useAsync: true);
            await stream.CopyToAsync(fileStream, cancellationToken).ConfigureAwait(false);

            var fileInfo = new FileInfo(resolved);
            return new
            {
                success = true,
                url,
                path = resolved,
                sizeBytes = fileInfo.Length,
                sizeFormatted = FormatFileSize(fileInfo.Length),
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"下载失败: {ex.Message}");
        }
    }

    // ── 反爬请求辅助 ──────────────────────────────────────────

    /// <summary>从 UA 池随机选取一个浏览器指纹。</summary>
    private static UserAgentProfile PickRandomUa()
        => UserAgentPool[Random.Shared.Next(UserAgentPool.Length)];

    /// <summary>换 UA 重试：优先选择与当前指纹移动端属性相反的配置（桌面→移动换端）。</summary>
    private static UserAgentProfile PickAlternateUa(UserAgentProfile current)
    {
        var opposite = UserAgentPool.FirstOrDefault(p => p.IsMobile != current.IsMobile);
        return opposite ?? UserAgentPool[Random.Shared.Next(UserAgentPool.Length)];
    }

    /// <summary>请求前随机节流延时（800-2000ms），模拟人工请求节奏，降低频率特征识别。</summary>
    private static async Task ThrottleAsync(CancellationToken cancellationToken)
    {
        var delay = Random.Shared.Next(ThrottleDelayMinMs, ThrottleDelayMaxMs + 1);
        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>构造带浏览器指纹头的 GET 请求（UA/Sec-CH-UA/Sec-Fetch-*/Referer 等按所选指纹动态设置）。</summary>
    private static HttpRequestMessage BuildGetRequest(string url, UserAgentProfile ua, string? referer)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", ua.UserAgent);
        req.Headers.TryAddWithoutValidation("sec-ch-ua", ua.SecChUa);
        req.Headers.TryAddWithoutValidation("sec-ch-ua-mobile", ua.IsMobile ? "?1" : "?0");
        req.Headers.TryAddWithoutValidation("sec-ch-ua-platform", $"\"{ua.Platform}\"");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "document");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "navigate");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-User", "?1");
        req.Headers.TryAddWithoutValidation("Upgrade-Insecure-Requests", "1");
        if (!string.IsNullOrEmpty(referer))
            req.Headers.TryAddWithoutValidation("Referer", referer);
        req.Headers.TryAddWithoutValidation("Accept",
            "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,*/*;q=0.8");
        req.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9,en;q=0.8");
        return req;
    }

    /// <summary>
    /// 带浏览器指纹的 GET 请求：可选节流 + 网络错误重试（重试间隔带 jitter 随机抖动）。
    /// 返回响应体字符串；多次网络失败返回 null。
    /// </summary>
    private static async Task<string?> SendGetAsync(string url, UserAgentProfile ua, string? referer,
        bool throttle, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt <= NetworkRetries; attempt++)
        {
            if (throttle)
                await ThrottleAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                using var req = BuildGetRequest(url, ua, referer);
                using var resp = await Client.SendAsync(req, cancellationToken).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    var bytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                    return Encoding.UTF8.GetString(bytes);
                }
            }
            catch (HttpRequestException)
            {
                // 网络错误，继续重试
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            if (attempt < NetworkRetries)
            {
                var jitter = Random.Shared.Next(RetryJitterMinMs, RetryJitterMaxMs + 1);
                await Task.Delay(jitter, cancellationToken).ConfigureAwait(false);
            }
        }
        return null;
    }

    // ── 落地文件辅助 ─────────────────────────────────────────

    /// <summary>把网页正文保存到工作区 outputs/web/ 目录，返回绝对路径。</summary>
    private static async Task<string> SaveWebPageAsync(string workspaceRoot, string url, string text, CancellationToken cancellationToken)
    {
        var fileName = $"{GetSafeFileNamePart(url)}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.txt";
        var relativePath = Path.Combine("outputs", "web", fileName);
        var resolved = ResolveDownloadPath(workspaceRoot, relativePath);
        RequireInsideWorkspace(workspaceRoot, resolved, relativePath);
        EnsureDownloadDirectory(resolved);
        await File.WriteAllTextAsync(resolved, text, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        return resolved;
    }

    /// <summary>从 URL 提取安全的文件名片段（域名），剔除非法文件名字符。</summary>
    private static string GetSafeFileNamePart(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
        {
            var invalid = Path.GetInvalidFileNameChars();
            var host = new string(uri.Host.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
            return host.Length > 0 ? host : "page";
        }
        return "page";
    }

    // ── 路径辅助（与 BasicTools 模式一致）──

    private static string ResolveDownloadPath(string workspaceRoot, string path)
    {
        if (Path.IsPathRooted(path))
            return Path.GetFullPath(path);
        return Path.GetFullPath(Path.Combine(workspaceRoot, path));
    }

    private static void RequireInsideWorkspace(string workspaceRoot, string resolvedPath, string originalPath)
    {
        var normalized = Path.GetFullPath(resolvedPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normalizedWs = Path.GetFullPath(workspaceRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        if (!normalized.StartsWith(normalizedWs, StringComparison.OrdinalIgnoreCase)
            && !normalized.Equals(normalizedWs.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"路径 {originalPath} 不在工作区 {workspaceRoot} 内");
    }

    private static void EnsureDownloadDirectory(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (dir is not null && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);
    }

    private static string FormatFileSize(long bytes)
    {
        return bytes switch
        {
            < 1024 => $"{bytes} B",
            < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
            < 1024 * 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
            _ => $"{bytes / (1024.0 * 1024 * 1024):F2} GB",
        };
    }

    private static string Truncate(string s, int maxChars)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Length <= maxChars ? s : s[..maxChars] + "...";
    }
}
