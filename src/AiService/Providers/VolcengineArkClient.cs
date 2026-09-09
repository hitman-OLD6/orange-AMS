namespace Orange.Ams.AiService.Providers;

using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Orange.Ams.Tools;

/// <summary>
/// 火山方舟聊天客户端--实现 IAiServiceClient。
/// 通过火山方舟 Ark API 调用豆包系列模型，支持思考模式（thinking + budget_tokens）。
/// 端点可配置为标准 API（/api/v3）或 Coding Plan（/api/coding），协议均为 OpenAI 兼容。
/// </summary>
[AiServiceProvider("volcengine")]
public sealed class VolcengineArkClient : IAiServiceClient
{
    public string ProviderName => "volcengine";

    /// <summary>默认配置实例（模仿 OrangeAppConfig.Default 模式）——默认值单一来源。</summary>
    public static VolcengineArkClient Default { get; } = new()
    {
        _model = "ark-code-latest",
        _enableThinking = false,
        _budgetTokens = null,
        _endpoint = "https://ark.cn-beijing.volces.com/api/v3",
        _requestTimeout = TimeSpan.FromMinutes(10),
        _streamChunkTimeout = TimeSpan.FromSeconds(100),
        _maxTokens = 32768
    };

    private HttpClient _httpClient = null!;
    private string _model = "";
    private bool _enableThinking;
    private int? _budgetTokens;
    private string _endpoint = "";
    private TimeSpan _requestTimeout;
    private TimeSpan _streamChunkTimeout;
    private int _maxTokens;

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public VolcengineArkClient() { }

    public void Initialize(JsonElement config, string apiKey)
    {
        var endpoint = config.TryGetProperty("endpoint", out var ep) && !string.IsNullOrWhiteSpace(ep.GetString())
            ? ep.GetString()! : Default._endpoint;
        _model = config.TryGetProperty("model", out var m) ? m.GetString()! : Default._model;
        _enableThinking = config.TryGetProperty("enableThinking", out var t) ? t.GetBoolean() : Default._enableThinking;
        _budgetTokens = config.TryGetProperty("budgetTokens", out var bt) && bt.TryGetInt32(out var btVal)
            ? btVal : Default._budgetTokens;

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
    {
        var config = new JsonObject
        {
            ["endpoint"] = Default._endpoint,
            ["model"] = Default._model,
            ["enableThinking"] = Default._enableThinking,
            ["requestTimeoutSeconds"] = Default._requestTimeout.TotalSeconds,
            ["streamChunkTimeoutSeconds"] = Default._streamChunkTimeout.TotalSeconds,
            ["maxTokens"] = Default._maxTokens
        };
        if (Default._budgetTokens is not null)
            config["budgetTokens"] = Default._budgetTokens;
        return config;
    }

    public async Task<AiResponse> SendAsync(AiRequest request, CancellationToken ct)
    {
        var apiRequest = BuildApiRequest(request);

        var json = JsonSerializer.Serialize(apiRequest, s_jsonOptions);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        HttpResponseMessage httpResponse;
        try
        {
            httpResponse = await _httpClient.SendAsync(httpRequest, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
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

        var responseBody = await httpResponse.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var apiResponse = JsonSerializer.Deserialize<ArkChatResponse>(responseBody, s_jsonOptions);

        if (apiResponse is null)
            throw new AiServiceException("", "服务返回空响应", null, AiErrorCategory.ServiceUnavailable);

        return ParseResponse(apiResponse);
    }

    public async IAsyncEnumerable<AiStreamChunk> SendStreamAsync(
        AiRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var apiRequest = BuildApiRequest(request);
        apiRequest.Stream = true;
        apiRequest.StreamOptions = new ArkStreamOptions { IncludeUsage = true };

        var json = JsonSerializer.Serialize(apiRequest, s_jsonOptions);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        HttpResponseMessage httpResponse;
        try
        {
            httpResponse = await _httpClient.SendAsync(httpRequest,
                HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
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

            ArkStreamChunk? chunk;
            try
            {
                chunk = JsonSerializer.Deserialize<ArkStreamChunk>(data, s_jsonOptions);
            }
            catch (JsonException ex)
            {
                Console.WriteLine($"[警告] Ark SSE 行 JSON 解析失败，跳过: {ex.Message}");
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

            // tool_calls 分片合并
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

    /// <summary>流式 tool_call 分片累积器。</summary>
    private sealed class StreamToolCallAccumulator
    {
        public string? Id;
        public string? Name;
        public StringBuilder Args = new();
    }

    private ArkChatRequest BuildApiRequest(AiRequest request)
    {
        var messages = request.Messages.Select(BuildMessage).ToArray();

        var apiRequest = new ArkChatRequest
        {
            Model = _model,
            Messages = messages,
            Stream = false,
            MaxTokens = request.Options.MaxTokens ?? _maxTokens,
            Temperature = request.Options.Temperature,
            TopP = request.Options.TopP,
            Thinking = _enableThinking ? new ArkThinking { Type = "enabled", BudgetTokens = _budgetTokens } : null
        };

        if (request.Tools is { Count: > 0 })
        {
            apiRequest.Tools = request.Tools
                .Select(t => new ArkTool { FunctionSchema = ExtractFunctionObject(t.FunctionSchema) })
                .ToArray();
            apiRequest.ToolChoice = "auto";
        }

        return apiRequest;
    }

    /// <summary>
    /// 从完整 function schema 中提取内层 function 对象。
    /// ToolSchemaBuilder 产出 { "type":"function", "function":{...} }，ArkTool 需要内层 function 对象。
    /// </summary>
    private static JsonElement ExtractFunctionObject(JsonElement fullSchema)
    {
        if (fullSchema.TryGetProperty("function", out var functionProp))
            return functionProp.Clone();
        return fullSchema;
    }

    private static ArkMessage BuildMessage(Message msg)
    {
        // 多 Fragment（如合并后的连续用户消息）按序拼接，Fragment 间以 \n\n 分隔
        var content = string.Join("\n\n", msg.Fragments.Select(f => f.Content));

        var message = new ArkMessage
        {
            Role = msg.Author.Label,
            Content = string.IsNullOrEmpty(content) ? "" : content
        };

        // 助手消息的工具调用
        if (msg.ToolCalls is { Count: > 0 })
        {
            message.ToolCalls = msg.ToolCalls.Select(tc => new ArkToolCall
            {
                Id = tc.Id,
                Function = new ArkToolCallFunction
                {
                    Name = tc.FunctionName,
                    Arguments = tc.ArgumentsJson
                }
            }).ToArray();
        }

        // thinking 模式：回传 reasoning_content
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

    private static AiResponse ParseResponse(ArkChatResponse response)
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
            HttpStatusCode.BadRequest => AiErrorCategory.GlobalFatal,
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

// ==================== Ark API JSON 模型 ====================

internal class ArkChatRequest
{
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    [JsonPropertyName("messages")] public ArkMessage[] Messages { get; set; } = [];
    [JsonPropertyName("stream")] public bool Stream { get; set; }
    [JsonPropertyName("max_tokens")] public int MaxTokens { get; set; } = 4096;
    [JsonPropertyName("temperature")] public double Temperature { get; set; } = 0.7;
    [JsonPropertyName("top_p")] public double? TopP { get; set; }
    [JsonPropertyName("tools")] public ArkTool[]? Tools { get; set; }
    [JsonPropertyName("tool_choice")] public string? ToolChoice { get; set; }
    [JsonPropertyName("thinking")] public ArkThinking? Thinking { get; set; }
    [JsonPropertyName("stream_options")] public ArkStreamOptions? StreamOptions { get; set; }
}

internal class ArkThinking
{
    [JsonPropertyName("type")] public string Type { get; set; } = "enabled";
    [JsonPropertyName("budget_tokens")] public int? BudgetTokens { get; set; }
}

internal class ArkMessage
{
    [JsonPropertyName("role")] public string Role { get; set; } = "";
    [JsonPropertyName("content")] public string? Content { get; set; } = "";
    [JsonPropertyName("reasoning_content")] public string? ReasoningContent { get; set; }
    [JsonPropertyName("tool_call_id")] public string? ToolCallId { get; set; }
    [JsonPropertyName("tool_calls")] public ArkToolCall[]? ToolCalls { get; set; }
}

internal class ArkTool
{
    [JsonPropertyName("type")] public string Type { get; set; } = "function";
    [JsonPropertyName("function")] public JsonElement FunctionSchema { get; set; }
}

internal class ArkToolCall
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("type")] public string Type { get; set; } = "function";
    [JsonPropertyName("function")] public ArkToolCallFunction? Function { get; set; }
}

internal class ArkToolCallFunction
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("arguments")] public string? Arguments { get; set; }
}

internal class ArkChatResponse
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("choices")] public ArkChoice[]? Choices { get; set; }
    [JsonPropertyName("usage")] public ArkUsage? Usage { get; set; }
}

internal class ArkChoice
{
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("message")] public ArkResponseMessage? Message { get; set; }
    [JsonPropertyName("finish_reason")] public string? FinishReason { get; set; }
}

internal class ArkResponseMessage
{
    [JsonPropertyName("role")] public string? Role { get; set; }
    [JsonPropertyName("content")] public string? Content { get; set; }
    [JsonPropertyName("reasoning_content")] public string? ReasoningContent { get; set; }
    [JsonPropertyName("tool_calls")] public ArkToolCall[]? ToolCalls { get; set; }
}

internal class ArkUsage
{
    [JsonPropertyName("prompt_tokens")] public int PromptTokens { get; set; }
    [JsonPropertyName("completion_tokens")] public int CompletionTokens { get; set; }
    [JsonPropertyName("total_tokens")] public int TotalTokens { get; set; }
    [JsonPropertyName("completion_tokens_details")] public ArkCompletionTokensDetails? CompletionTokensDetails { get; set; }
}

internal class ArkCompletionTokensDetails
{
    [JsonPropertyName("reasoning_tokens")] public int ReasoningTokens { get; set; }
}

internal class ArkStreamOptions
{
    [JsonPropertyName("include_usage")] public bool IncludeUsage { get; set; }
}

// ==================== Ark 流式 API JSON 模型 ====================

internal class ArkStreamChunk
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("choices")] public ArkStreamChoice[]? Choices { get; set; }
    [JsonPropertyName("usage")] public ArkUsage? Usage { get; set; }
}

internal class ArkStreamChoice
{
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("delta")] public ArkStreamDelta? Delta { get; set; }
    [JsonPropertyName("finish_reason")] public string? FinishReason { get; set; }
}

internal class ArkStreamDelta
{
    [JsonPropertyName("content")] public string? Content { get; set; }
    [JsonPropertyName("reasoning_content")] public string? ReasoningContent { get; set; }
    [JsonPropertyName("tool_calls")] public ArkStreamToolCall[]? ToolCalls { get; set; }
}

internal class ArkStreamToolCall
{
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("function")] public ArkToolCallFunction? Function { get; set; }
}
