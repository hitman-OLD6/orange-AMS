namespace Orange.Ams.AiService;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// AI 服务客户端接口——服务商适配接口（纯协议层）。
/// 职责：发送 API 请求 + 翻译服务商特有异常为 AMS 硬错误分类。不持有重试逻辑。
/// </summary>
public interface IAiServiceClient
{
    /// <summary>服务商名称（如 "deepseek"/"openai"），用于 provider→client 映射。</summary>
    string ProviderName { get; }

    /// <summary>两阶段反序列化的第二阶段：从 config 读取服务商特有字段。</summary>
    void Initialize(JsonElement config, string apiKey);

    /// <summary>
    /// 返回本 client 的服务商特有字段默认值（endpoint/model/...），供 AiServiceManager 生成占位配置文件使用。
    /// 默认实现返回空 JsonObject（未覆写的 client 不贡献特有字段）。
    /// </summary>
    JsonObject GetDefaultConfig() => new();

    /// <summary>发送 API 请求并返回响应，失败时抛 AiServiceException。</summary>
    Task<AiResponse> SendAsync(AiRequest request, CancellationToken ct);

    /// <summary>
    /// 流式发送请求，逐步 yield AiStreamChunk（Thinking/Content）。
    /// 流结束时 yield 一个 Done chunk，携带完整 AiResponse（client 内部累积）。
    /// 失败时抛 AiServiceException（与非流式一致的异常翻译）。
    /// 不支持流式的 client 使用默认实现（抛 NotSupportedException）。
    /// </summary>
    IAsyncEnumerable<AiStreamChunk> SendStreamAsync(AiRequest request, CancellationToken ct)
        => throw new NotSupportedException("此 client 不支持流式");
}
