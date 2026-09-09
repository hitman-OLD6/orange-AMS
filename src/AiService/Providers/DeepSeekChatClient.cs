namespace Orange.Ams.AiService.Providers;

using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Orange.Ams.Tools;

/// <summary>
/// DeepSeek 聊天客户端——实现 IAiServiceClient。
/// </summary>
[AiServiceProvider("deepseek")]
public sealed class DeepSeekChatClient : IAiServiceClient
{
    public string ProviderName => "deepseek";

    /// <summary>默认配置实例（模仿 OrangeAppConfig.Default 模式）——默认值单一来源。</summary>
    public static DeepSeekChatClient Default { get; } = new()
    {
        _model = "deepseek-v4-flash",
        _enableThinking = false,
        _reasoningEffort = "medium",
        _endpoint = "https://api.deepseek.com",
        _requestTimeout = TimeSpan.FromMinutes(10),
        _streamChunkTimeout = TimeSpan.FromSeconds(100),
        _maxTokens = 32768
    };

    private HttpClient _httpClient = null!;
    private string _model = "";
    private bool _enableThinking;
    private string _reasoningEffort = "";
    private string _endpoint = "";
    private TimeSpan _requestTimeout;
    private TimeSpan _streamChunkTimeout;
    private int _maxTokens;

    public DeepSeekChatClient() { }

    public void Initialize(JsonElement config, string apiKey)
    {
        var endpoint = config.TryGetProperty("endpoint", out var ep) && !string.IsNullOrWhiteSpace(ep.GetString())
            ? ep.GetString()! : Default._endpoint;
        _model = config.TryGetProperty("model", out var m) ? m.GetString()! : Default._model;
        _enableThinking = config.TryGetProperty("enableThinking", out var t) ? t.GetBoolean() : Default._enableThinking;
        _reasoningEffort = config.TryGetProperty("reasoningEffort", out var r) ? r.GetString()! : Default._reasoningEffort;

        var reqTimeout = config.TryGetProperty("requestTimeoutSeconds", out var rt) && rt.TryGetDouble(out var rtd)
            ? TimeSpan.FromSeconds(rtd) : Default._requestTimeout;
        _streamChunkTimeout = config.TryGetProperty("streamChunkTimeoutSeconds", out var sc) && sc.TryGetDouble(out var scd)
            ? TimeSpan.FromSeconds(scd) : Default._streamChunkTimeout;
        _maxTokens = config.TryGetProperty("maxTokens", out var mt) && mt.TryGetInt32(out var mtVal)
            ? mtVal : Default._maxTokens;

        _httpClient = new HttpClient
        {
            BaseAddress = new Uri(endpoint.TrimEnd('/') + "/"),
            Timeout = reqTimeout
        };
        _httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}");
        _httpClient.DefaultRequestHeaders.Add("Accept", "application/json");
    }

    /// <summary>返回本 client 服务商特有字段默认值（占位配置文件用）。</summary>
    public JsonObject GetDefaultConfig()
        => new()
        {
            ["endpoint"] = Default._endpoint,
            ["model"] = Default._model,
            ["enableThinking"] = Default._enableThinking,
            ["reasoningEffort"] = Default._reasoningEffort,
            ["requestTimeoutSeconds"] = Default._requestTimeout.TotalSeconds,
            ["streamChunkTimeoutSeconds"] = Default._streamChunkTimeout.TotalSeconds,
            ["maxTokens"] = Default._maxTokens
        };

    public async Task<AiResponse> SendAsync(AiRequest request, CancellationToken ct)
    {
        var apiRequest = BuildApiRequest(request);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = JsonContent.Create(apiRequest, DeepSeekJsonContext.Default.DeepSeekChatRequest)
        };

        HttpResponseMessage httpResponse;
        try
        {
            httpResponse = await _httpClient.SendAsync(httpRequest, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            // C1 修复：所有 HttpRequestException 均翻译，不限定 SocketException
            // DNS/TLS/连接拒绝等 InnerException 非 SocketException 的场景也覆盖
            var category = ex.InnerException is System.Net.Sockets.SocketException
                ? AiErrorCategory.GlobalFatal
                : AiErrorCategory.Transient;
            throw new AiServiceException("", $"网络请求失败: {ex.Message}", ex, category);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AiServiceException("", "请求超时", null, AiErrorCategory.Transient);
        }

        if (!httpResponse.IsSuccessStatusCode)
        {
            // M4 修复：ReadAsStringAsync 本身可能抛异常，需翻译
            string errorBody;
            try
            {
                errorBody = await httpResponse.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch (Exception readEx) when (readEx is not OperationCanceledException)
            {
                throw new AiServiceException("", $"读取错误响应体失败: {readEx.Message}", readEx, AiErrorCategory.ServiceUnavailable);
            }
            throw TranslateHttpError(httpResponse.StatusCode, httpResponse.Headers, errorBody);
        }

        var apiResponse = await httpResponse.Content
            .ReadFromJsonAsync(DeepSeekJsonContext.Default.DeepSeekChatResponse, ct)
            .ConfigureAwait(false);

        // C7 修复：null 检查，防止 NRE 穿透
        if (apiResponse is null)
            throw new AiServiceException("", "服务返回空响应", null, AiErrorCategory.ServiceUnavailable);

        return ParseResponse(apiResponse);
    }

    /// <summary>
    /// 流式发送请求，逐步 yield AiStreamChunk（Thinking/Content），流结束 yield Done chunk。
    /// SSE 解析：逐行读取 data: 前缀行，反序列化为 DeepSeekStreamChunk。
    /// </summary>
    public async IAsyncEnumerable<AiStreamChunk> SendStreamAsync(
        AiRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var apiRequest = BuildApiRequest(request);
        apiRequest.Stream = true;
        apiRequest.StreamOptions = new DeepSeekStreamOptions { IncludeUsage = true };

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = JsonContent.Create(apiRequest, DeepSeekJsonContext.Default.DeepSeekChatRequest)
        };

        HttpResponseMessage httpResponse;
        try
        {
            httpResponse = await _httpClient.SendAsync(httpRequest,
                HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            // C1 修复：所有 HttpRequestException 均翻译
            var category = ex.InnerException is System.Net.Sockets.SocketException
                ? AiErrorCategory.GlobalFatal
                : AiErrorCategory.Transient;
            throw new AiServiceException("", $"网络请求失败: {ex.Message}", ex, category);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AiServiceException("", "请求超时", null, AiErrorCategory.Transient);
        }

        using var response = httpResponse;
        if (!response.IsSuccessStatusCode)
        {
            string errorBody;
            try
            {
                errorBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch (Exception readEx) when (readEx is not OperationCanceledException)
            {
                throw new AiServiceException("", $"读取错误响应体失败: {readEx.Message}", readEx, AiErrorCategory.ServiceUnavailable);
            }
            throw TranslateHttpError(response.StatusCode, response.Headers, errorBody);
        }

        // SSE 解析
        var responseStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(responseStream);

        var thinkingBuilder = new StringBuilder();
        var contentBuilder = new StringBuilder();
        var toolCallDict = new Dictionary<int, StreamToolCallAccumulator>();
        AiUsage? usage = null;
        string? finishReason = null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            // 每块读取独立超时（默认 100s），防止服务端卡死时无限等待
            using var readTimeout = new CancellationTokenSource(_streamChunkTimeout);
            using var readCt = CancellationTokenSource.CreateLinkedTokenSource(ct, readTimeout.Token);
            string? line;
            try
            {
                line = await reader.ReadLineAsync(readCt.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (readTimeout.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                throw new AiServiceException("", "流式读取超时：未收到新数据块", null, AiErrorCategory.Transient);
            }

            if (line == null) break;

            if (!line.StartsWith("data: ")) continue;
            var data = line["data: ".Length..];

            if (data == "[DONE]") break;

            DeepSeekStreamChunk? chunk;
            try
            {
                chunk = JsonSerializer.Deserialize(data, DeepSeekJsonContext.Default.DeepSeekStreamChunk);
            }
            catch (JsonException ex)
            {
                // M1 修复：记录日志而非完全静默跳过
                Console.WriteLine($"[警告] DeepSeek SSE 行 JSON 解析失败，跳过: {ex.Message}");
                continue;
            }

            if (chunk == null) continue;

            // 处理 usage（最后一个 chunk 携带）
            if (chunk.Usage is not null)
            {
                var thinkingTokens = chunk.Usage.CompletionTokensDetails?.ReasoningTokens;
                usage = new AiUsage(
                    chunk.Usage.PromptTokens,
                    chunk.Usage.CompletionTokens,
                    thinkingTokens > 0 ? thinkingTokens : null);
            }

            if (chunk.Choices is null || chunk.Choices.Length == 0) continue;

            // 捕获 finish_reason（length=截断）——只在最后一个 chunk 携带非空值
            if (chunk.Choices[0].FinishReason is { } fr)
                finishReason = fr;

            var delta = chunk.Choices[0].Delta;
            if (delta == null) continue;

            // reasoning_content 增量
            if (!string.IsNullOrEmpty(delta.ReasoningContent))
            {
                thinkingBuilder.Append(delta.ReasoningContent);
                yield return AiStreamChunk.Thinking(delta.ReasoningContent);
            }

            // content 增量
            if (!string.IsNullOrEmpty(delta.Content))
            {
                contentBuilder.Append(delta.Content);
                yield return AiStreamChunk.Content(delta.Content);
            }

            // tool_calls 分片合并（不 yield，仅累积）
            if (delta.ToolCalls is { Length: > 0 })
            {
                foreach (var tc in delta.ToolCalls)
                {
                    if (!toolCallDict.TryGetValue(tc.Index, out var acc))
                    {
                        acc = new StreamToolCallAccumulator();
                        toolCallDict[tc.Index] = acc;
                    }
                    if (tc.Id is not null) acc.Id = tc.Id;
                    if (tc.Function?.Name is not null) acc.Name = tc.Function.Name;
                    if (tc.Function?.Arguments is not null) acc.Args.Append(tc.Function.Arguments);
                }
            }
        }

        // 截断处理（2026-08-10 更改替代，见 tool-call-truncation-pending 实现 S4）：
        // max_tokens 截断（finish_reason="length"）不是服务故障，不抛异常阻止数据进入流程。
        // 不完整工具调用参数由 ToolExecutionSystem 参数解析层标 Error，LLM 下一轮自行重试（ADR 0027）。

        // 构造完整 AiResponse
        IReadOnlyList<MessageToolCall>? toolCalls = null;
        if (toolCallDict.Count > 0)
        {
            toolCalls = toolCallDict
                .OrderBy(kv => kv.Key)
                .Select(kv => new MessageToolCall(
                    kv.Value.Id ?? "",
                    kv.Value.Name ?? "",
                    kv.Value.Args.ToString()))
                .ToList().AsReadOnly();
        }

        var finalResponse = new AiResponse(
            contentBuilder.Length > 0 ? contentBuilder.ToString() : null,
            thinkingBuilder.Length > 0 ? thinkingBuilder.ToString() : null,
            toolCalls,
            usage,
            finishReason);

        yield return AiStreamChunk.Done(finalResponse);
    }

    /// <summary>流式 tool_call 分片累积器（按 index 合并 id/name/arguments）。</summary>
    private sealed class StreamToolCallAccumulator
    {
        public string? Id;
        public string? Name;
        public StringBuilder Args = new();
    }

    private DeepSeekChatRequest BuildApiRequest(AiRequest request)
    {
        var messages = request.Messages.Select(BuildMessage).ToArray();

        var apiRequest = new DeepSeekChatRequest
        {
            Model = _model,
            Messages = messages,
            Stream = false,
            MaxTokens = request.Options.MaxTokens ?? _maxTokens,
            Temperature = request.Options.Temperature,
            Thinking = _enableThinking ? new DeepSeekThinking { Type = "enabled" } : null,
            ReasoningEffort = _enableThinking ? _reasoningEffort : null
        };

        // 决策 95：从完整 schema 中提取内层 function 对象（含 name/description/parameters）
        // ToolSchemaBuilder.BuildFunctionSchema 产出 { "type":"function", "function":{...} }
        // DeepSeekTool 序列化为 { "type":"function", "function":<FunctionSchema> }
        // 所以 FunctionSchema 应为内层 function 对象，避免双重嵌套
        if (request.Tools is { Count: > 0 })
        {
            apiRequest.Tools = request.Tools
                .Select(t => new DeepSeekTool { FunctionSchema = ExtractFunctionObject(t.FunctionSchema) })
                .ToArray();
            apiRequest.ToolChoice = "auto";
        }

        return apiRequest;
    }

    /// <summary>
    /// 从完整 function schema 中提取内层 function 对象。
    /// ToolSchemaBuilder 产出 { "type":"function", "function":{ "name":..., "description":..., "parameters":... } }
    /// DeepSeekTool 需要内层 function 对象作为 FunctionSchema。
    /// </summary>
    private static JsonElement ExtractFunctionObject(JsonElement fullSchema)
    {
        if (fullSchema.TryGetProperty("function", out var functionProp))
            return functionProp.Clone();
        return fullSchema;
    }

    private static DeepSeekMessage BuildMessage(Message msg)
    {
        // 多 Fragment（如合并后的连续用户消息）按序拼接，Fragment 间以 \n\n 分隔
        var content = string.Join("\n\n", msg.Fragments.Select(f => f.Content));

        var message = new DeepSeekMessage
        {
            Role = msg.Author.Label,
            // 不将 "" 转为 null：部分 API（如 DeepSeek）在校验时可能把 null content
            // 与 null ToolCalls 的组合视为 "content or tool_calls must be set" 而拒收。
            // 保留 "" 可确保 content 字段始终存在有效字符串值。
            Content = string.IsNullOrEmpty(content) ? "" : content
        };

        // 助手消息的工具调用（协议折叠后的 ToolCalls 字段）
        if (msg.ToolCalls is { Count: > 0 })
        {
            message.ToolCalls = msg.ToolCalls.Select(tc => new DeepSeekToolCall
            {
                Id = tc.Id,
                Function = new DeepSeekToolCallFunction
                {
                    Name = tc.FunctionName,
                    Arguments = tc.ArgumentsJson
                }
            }).ToArray();
        }

        // thinking 模式：回传 reasoning_content（DeepSeek v4 要求含 tool_calls 的 assistant 携带）
        if (!string.IsNullOrEmpty(msg.ReasoningContent))
        {
            message.ReasoningContent = msg.ReasoningContent;
        }

        // 工具结果消息
        if (msg.Author == AuthorRole.Tool && msg.ToolCallId != null)
        {
            message.ToolCallId = msg.ToolCallId;
        }

        return message;
    }

    private static AiResponse ParseResponse(DeepSeekChatResponse response)
    {
        var choice = response.Choices?[0];
        var content = choice?.Message?.Content;
        var thinkingContent = choice?.Message?.ReasoningContent;
        var finishReason = choice?.FinishReason;

        IReadOnlyList<MessageToolCall>? toolCalls = null;
        if (choice?.Message?.ToolCalls is { Length: > 0 })
        {
            toolCalls = choice.Message.ToolCalls.Select(tc => new MessageToolCall(
                tc.Id ?? "",
                tc.Function?.Name ?? "",
                tc.Function?.Arguments ?? "{}")).ToList().AsReadOnly();
        }

        AiUsage? usage = null;
        if (response.Usage is not null)
        {
            var thinkingTokens = response.Usage.CompletionTokensDetails?.ReasoningTokens;
            usage = new AiUsage(
                response.Usage.PromptTokens,
                response.Usage.CompletionTokens,
                thinkingTokens > 0 ? thinkingTokens : null);
        }

        return new AiResponse(content, thinkingContent, toolCalls, usage, finishReason);
    }

    private static AiServiceException TranslateHttpError(HttpStatusCode statusCode,
        System.Net.Http.Headers.HttpResponseHeaders headers, string errorBody)
    {
        var category = statusCode switch
        {
            HttpStatusCode.TooManyRequests => AiErrorCategory.Transient,
            HttpStatusCode.RequestTimeout => AiErrorCategory.Transient,
            HttpStatusCode.BadRequest => AiErrorCategory.GlobalFatal, // 400: 请求格式错误，重试无意义
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound
                => AiErrorCategory.ServiceUnavailable,
            _ when (int)statusCode >= 500 => AiErrorCategory.ServiceUnavailable,
            _ => AiErrorCategory.ServiceUnavailable
        };

        TimeSpan? retryAfter = null;
        if (statusCode == HttpStatusCode.TooManyRequests && headers.RetryAfter?.Delta is { } delta)
            retryAfter = delta;

        var detail = string.IsNullOrWhiteSpace(errorBody) ? $"{(int)statusCode} 错误" : $"{(int)statusCode} 错误: {errorBody}";
        return new AiServiceException("", detail, null, category, retryAfter);
    }
}

// ==================== DeepSeek API JSON 模型 ====================

internal class DeepSeekChatRequest
{
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    [JsonPropertyName("messages")] public DeepSeekMessage[] Messages { get; set; } = [];
    [JsonPropertyName("stream")] public bool Stream { get; set; }
    [JsonPropertyName("max_tokens")] public int MaxTokens { get; set; } = 4096;
    [JsonPropertyName("temperature")] public double Temperature { get; set; } = 0.7;
    [JsonPropertyName("tools")] public DeepSeekTool[]? Tools { get; set; }
    [JsonPropertyName("tool_choice")] public string? ToolChoice { get; set; }
    [JsonPropertyName("thinking")] public DeepSeekThinking? Thinking { get; set; }
    [JsonPropertyName("reasoning_effort")] public string? ReasoningEffort { get; set; }
    [JsonPropertyName("stream_options")] public DeepSeekStreamOptions? StreamOptions { get; set; }
}

internal class DeepSeekThinking
{
    [JsonPropertyName("type")] public string Type { get; set; } = "enabled";
}

internal class DeepSeekMessage
{
    [JsonPropertyName("role")] public string Role { get; set; } = "";
    [JsonPropertyName("content")] public string? Content { get; set; } = "";
    [JsonPropertyName("reasoning_content")] public string? ReasoningContent { get; set; }
    [JsonPropertyName("tool_call_id")] public string? ToolCallId { get; set; }
    [JsonPropertyName("tool_calls")] public DeepSeekToolCall[]? ToolCalls { get; set; }
}

// 决策 95：直接用 FunctionSchema（JsonElement），不引入 JsonObject
internal class DeepSeekTool
{
    [JsonPropertyName("type")] public string Type { get; set; } = "function";
    [JsonPropertyName("function")] public JsonElement FunctionSchema { get; set; }
}

internal class DeepSeekToolCall
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("type")] public string Type { get; set; } = "function";
    [JsonPropertyName("function")] public DeepSeekToolCallFunction? Function { get; set; }
}

internal class DeepSeekToolCallFunction
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("arguments")] public string? Arguments { get; set; }
}

internal class DeepSeekChatResponse
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("choices")] public DeepSeekChoice[]? Choices { get; set; }
    [JsonPropertyName("usage")] public DeepSeekUsage? Usage { get; set; }
}

internal class DeepSeekChoice
{
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("message")] public DeepSeekResponseMessage? Message { get; set; }
    [JsonPropertyName("finish_reason")] public string? FinishReason { get; set; }
}

internal class DeepSeekResponseMessage
{
    [JsonPropertyName("role")] public string? Role { get; set; }
    [JsonPropertyName("content")] public string? Content { get; set; }
    [JsonPropertyName("reasoning_content")] public string? ReasoningContent { get; set; }
    [JsonPropertyName("tool_calls")] public DeepSeekToolCall[]? ToolCalls { get; set; }
}

internal class DeepSeekUsage
{
    [JsonPropertyName("prompt_tokens")] public int PromptTokens { get; set; }
    [JsonPropertyName("completion_tokens")] public int CompletionTokens { get; set; }
    [JsonPropertyName("total_tokens")] public int TotalTokens { get; set; }
    [JsonPropertyName("completion_tokens_details")] public DeepSeekCompletionTokensDetails? CompletionTokensDetails { get; set; }
}

internal class DeepSeekCompletionTokensDetails
{
    [JsonPropertyName("reasoning_tokens")] public int ReasoningTokens { get; set; }
}

internal class DeepSeekStreamOptions
{
    [JsonPropertyName("include_usage")] public bool IncludeUsage { get; set; }
}

// ==================== DeepSeek 流式 API JSON 模型 ====================

internal class DeepSeekStreamChunk
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("choices")] public DeepSeekStreamChoice[]? Choices { get; set; }
    [JsonPropertyName("usage")] public DeepSeekUsage? Usage { get; set; }
}

internal class DeepSeekStreamChoice
{
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("delta")] public DeepSeekStreamDelta? Delta { get; set; }
    [JsonPropertyName("finish_reason")] public string? FinishReason { get; set; }
}

internal class DeepSeekStreamDelta
{
    [JsonPropertyName("content")] public string? Content { get; set; }
    [JsonPropertyName("reasoning_content")] public string? ReasoningContent { get; set; }
    [JsonPropertyName("tool_calls")] public DeepSeekStreamToolCall[]? ToolCalls { get; set; }
}

internal class DeepSeekStreamToolCall
{
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("function")] public DeepSeekToolCallFunction? Function { get; set; }
}

[JsonSerializable(typeof(DeepSeekChatRequest))]
[JsonSerializable(typeof(DeepSeekChatResponse))]
[JsonSerializable(typeof(DeepSeekStreamChunk))]
internal partial class DeepSeekJsonContext : JsonSerializerContext;
