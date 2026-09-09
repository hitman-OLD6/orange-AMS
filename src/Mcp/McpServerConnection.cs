using System.Net.Sockets;
using ModelContextProtocol.Client;

namespace Orange.Ams.Mcp;

/// <summary>
/// MCP Server 运行时连接--封装 McpClient + ServerId。
/// </summary>
public sealed class McpServerConnection : IAsyncDisposable
{
    private bool _disposed;

    public string ServerId { get; }
    public McpClient Client { get; }

    internal McpServerConnection(string serverId, McpClient client)
    {
        ServerId = serverId ?? throw new ArgumentNullException(nameof(serverId));
        Client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public static async Task<McpServerConnection> ConnectAsync(McpServerConfig config, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);

        IClientTransport transport;
        if (config.Transport == McpTransport.Stdio)
        {
            if (string.IsNullOrEmpty(config.Command))
                throw new ArgumentException("Stdio transport requires a Command.");

            var transportOpts = new StdioClientTransportOptions
            {
                Command = config.Command,
                Arguments = (config.Arguments ?? Array.Empty<string>()).ToList()
            };
            transport = new StdioClientTransport(transportOpts);
        }
        else if (config.Transport == McpTransport.Http)
        {
            if (string.IsNullOrEmpty(config.Url))
                throw new ArgumentException("HTTP transport requires a URL.");

            var transportOpts = new HttpClientTransportOptions
            {
                Endpoint = new Uri(config.Url),
                TransportMode = HttpTransportMode.StreamableHttp,
                ConnectionTimeout = TimeSpan.FromSeconds(60),
            };

            var httpClient = CreateCompatHttpClient();
            transport = new HttpClientTransport(transportOpts, httpClient, ownsHttpClient: true);
        }
        else
        {
            throw new ArgumentException($"Unsupported transport: {config.Transport}");
        }

        // Godot MCP 服务器在响应后立即关闭连接（peer.disconnect_from_host），
        // 可能导致 TCP RST 先于响应数据到达客户端。
        // 重试机制处理这种竞态条件。
        const int maxRetries = 3;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                // 每次重试需要新 transport（旧 transport 的连接可能已失效）
                var client = await McpClient.CreateAsync(
                    config.Transport == McpTransport.Http
                        ? CreateHttpTransport(config)
                        : transport,
                    cancellationToken: ct).ConfigureAwait(false);
                return new McpServerConnection(config.ServerId, client);
            }
            catch (Exception ex) when (attempt < maxRetries && IsTransientError(ex))
            {
                await Task.Delay(500 * attempt, ct).ConfigureAwait(false);
            }
        }
    }

    private static bool IsTransientError(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is SocketException se && se.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted)
                return true;
            if (e is IOException)
                return true;
        }
        return false;
    }

    private static IClientTransport CreateHttpTransport(McpServerConfig config)
    {
        var transportOpts = new HttpClientTransportOptions
        {
            Endpoint = new Uri(config.Url!),
            TransportMode = HttpTransportMode.StreamableHttp,
            ConnectionTimeout = TimeSpan.FromSeconds(60),
        };
        var httpClient = CreateCompatHttpClient();
        return new HttpClientTransport(transportOpts, httpClient, ownsHttpClient: true);
    }

    /// <summary>
    /// 创建兼容简单 HTTP 服务器的 HttpClient：
    /// - DelegatingHandler 缓冲请求体强制 Content-Length（避免 chunked encoding）
    /// - Connection: close 防止连接池复用已关闭的连接
    /// - HTTP/1.1
    /// </summary>
    private static HttpClient CreateCompatHttpClient()
    {
        var inner = new SocketsHttpHandler();
        var handler = new ContentLengthHandler(inner);
        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMinutes(5),
            DefaultRequestVersion = new Version(1, 1),
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await Client.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// 强制 Content-Length：缓冲请求体为 ByteArrayContent，避免 chunked encoding。
/// 同时设置 Connection: close 防止连接池复用。
/// </summary>
file sealed class ContentLengthHandler : DelegatingHandler
{
    public ContentLengthHandler(HttpMessageHandler innerHandler) : base(innerHandler) { }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.ConnectionClose = true;
        request.Version = new Version(1, 1);
        request.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;

        if (request.Content is not null)
        {
            var buffer = await request.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            var newContent = new ByteArrayContent(buffer);
            foreach (var header in request.Content.Headers)
                newContent.Headers.TryAddWithoutValidation(header.Key, header.Value);
            request.Content = newContent;
        }

        return await base.SendAsync(request, ct).ConfigureAwait(false);
    }
}
