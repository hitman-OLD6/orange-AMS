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
/// Qwen 聊天客户端--实现 IAiServiceClient + IVisionCapable。
/// 通过 DashScope OpenAI 兼容模式调用 Qwen3.7-Plus，支持视觉输入（image_url content array）。
/// </summary>
[AiServiceProvider("qwen")]
public sealed class QwenChatClient : IAiServiceClient, IVisionCapable
{
    public string ProviderName => "qwen";

    /// <summary>默认配置实例（模仿 OrangeAppConfig.Default 模式）——默认值单一来源。</summary>
    public static QwenChatClient Default { get; } = new()
    {
        _model = "qwen3.7-plus",
        _enableThinking = false,
        _endpoint = "https://dashscope.aliyuncs.com/compatible-mode/v1",
        _requestTimeout = TimeSpan.FromMinutes(10),
        _streamChunkTimeout = TimeSpan.FromSeconds(100),
        _maxTokens = 32768
    };

    private HttpClient _httpClient = null!;
    private string _model = "";
    private bool _enableThinking;
    private string _endpoint = "";
    private TimeSpan _requestTimeout;
    private TimeSpan _streamChunkTimeout;
    private int _maxTokens;

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public QwenChatClient() { }

    public void Initialize(JsonElement config, string apiKey)
    {
        var endpoint = config.TryGetProperty("endpoint", out var ep) && !string.IsNullOrWhiteSpace(ep.GetString())
            ? ep.GetString()! : Default._endpoint;
        _model = config.TryGetProperty("model", out var m) ? m.GetString()! : Default._model;
        _enableThinking = config.TryGetProperty("enableThinking", out var t) ? t.GetBoolean() : Default._enableThinking;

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
            ["requestTimeoutSeconds"] = Default._requestTimeout.TotalSeconds,
            ["streamChunkTimeoutSeconds"] = Default._streamChunkTimeout.TotalSeconds,
            ["maxTokens"] = Default._maxTokens
        };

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
        var apiResponse = JsonSerializer.Deserialize<QwenChatResponse>(responseBody, s_jsonOptions);

        if (apiResponse is null)
            throw new AiServiceException("", "服务返回空响应", null, AiErrorCategory.ServiceUnavailable);

        return ParseResponse(apiResponse);
    }

    /// <summary>
    /// 流式发送请求，逐步 yield AiStreamChunk（Thinking/Content），流结束 yield Done chunk。
    /// </summary>
    public async IAsyncEnumerable<AiStreamChunk> SendStreamAsync(
        AiRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var apiRequest = BuildApiRequest(request);
        apiRequest.Stream = true;
        apiRequest.StreamOptions = new QwenStreamOptions { IncludeUsage = true };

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

            QwenStreamChunk? chunk;
            try
            {
                chunk = JsonSerializer.Deserialize<QwenStreamChunk>(data, s_jsonOptions);
            }
            catch (JsonException ex)
            {
                Console.WriteLine($"[警告] Qwen SSE 行 JSON 解析失败，跳过: {ex.Message}");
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

    // ★ IVisionCapable 实现
    public void ApplyVisionContent(List<Message> messages, IReadOnlyList<ExtendedModalityEntry> entries)
    {
        foreach (var entry in entries)
        {
            for (var i = 0; i < messages.Count; i++)
            {
                if (messages[i].Tags.Contains("modality_placeholder")
                    && messages[i].Tags.Contains(entry.ModalityGuid))
                {
                    messages[i] = BuildVisionMessage(entry);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// 构造视觉占位 message 的替换 message。
    /// 将图片数据编码为 data URI base64，放入 Fragment.Content，并标记 "image_url" tag。
    /// BuildMessage 时检测 "image_url" tag 并转为 OpenAI 兼容的 content 数组。
    /// </summary>
    private static Message BuildVisionMessage(ExtendedModalityEntry entry)
    {
        var base64 = Convert.ToBase64String(entry.Data);
        var dataUri = $"data:{entry.MimeType};base64,{base64}";

        var fragment = new Fragment(Guid.NewGuid().ToString(), dataUri);
        var message = new Message(
            Guid.NewGuid().ToString(),
            AuthorRole.User,
            new[] { fragment });
        message.Tags.Add("image_url");
        message.Tags.Add(entry.ModalityGuid);

        return message;
    }

    private QwenChatRequest BuildApiRequest(AiRequest request)
    {
        var messages = request.Messages.Select(BuildMessage).ToArray();

        var apiRequest = new QwenChatRequest
        {
            Model = _model,
            Messages = messages,
            Stream = false,
            MaxTokens = request.Options.MaxTokens ?? _maxTokens,
            Temperature = request.Options.Temperature,
            TopP = request.Options.TopP,
            EnableThinking = _enableThinking ? true : null
        };

        if (request.Tools is { Count: > 0 })
        {
            apiRequest.Tools = request.Tools
                .Select(t => new QwenTool { FunctionSchema = ExtractFunctionObject(t.FunctionSchema) })
                .ToArray();
            apiRequest.ToolChoice = "auto";
        }

        return apiRequest;
    }

    /// <summary>
    /// 从完整 function schema 中提取内层 function 对象。
    /// ToolSchemaBuilder 产出 { "type":"function", "function":{...} }，QwenTool 需要内层 function 对象。
    /// </summary>
    private static JsonElement ExtractFunctionObject(JsonElement fullSchema)
    {
        if (fullSchema.TryGetProperty("function", out var functionProp))
            return functionProp.Clone();
        return fullSchema;
    }

    /// <summary>
    /// 构造 Qwen API message。视觉 message（含 "image_url" tag）的 content 为多部分数组
    /// （text + image_url data URI base64），普通消息 content 为字符串。
    /// </summary>
    private static QwenMessage BuildMessage(Message msg)
    {
        var message = new QwenMessage
        {
            Role = msg.Author.Label
        };

        // 视觉 message：content 为多部分数组（OpenAI 兼容格式）
        if (msg.Tags.Contains("image_url"))
        {
            var dataUri = msg.Fragments.First().Content;
            message.Content = new QwenContentPart[]
            {
                new() { Type = "text", Text = "请分析这张图片" },
                new() { Type = "image_url", ImageUrl = new QwenImageUrl { Url = dataUri } }
            };
        }
        else
        {
            // 普通文本 message：content 为字符串（多 Fragment 间以 \n\n 分隔，如合并后的连续用户消息）
            var content = string.Join("\n\n", msg.Fragments.Select(f => f.Content));
            message.Content = string.IsNullOrEmpty(content) ? "" : content;
        }

        // 助手消息的工具调用
        if (msg.ToolCalls is { Count: > 0 })
        {
            message.ToolCalls = msg.ToolCalls.Select(tc => new QwenToolCall
            {
                Id = tc.Id,
                Function = new QwenToolCallFunction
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

    private static AiResponse ParseResponse(QwenChatResponse response)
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

// ==================== Qwen API JSON 模型 ====================

internal class QwenChatRequest
{
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    [JsonPropertyName("messages")] public QwenMessage[] Messages { get; set; } = [];
    [JsonPropertyName("stream")] public bool Stream { get; set; }
    [JsonPropertyName("max_tokens")] public int MaxTokens { get; set; } = 4096;
    [JsonPropertyName("temperature")] public double Temperature { get; set; } = 0.7;
    [JsonPropertyName("top_p")] public double? TopP { get; set; }
    [JsonPropertyName("tools")] public QwenTool[]? Tools { get; set; }
    [JsonPropertyName("tool_choice")] public string? ToolChoice { get; set; }
    [JsonPropertyName("enable_thinking")] public bool? EnableThinking { get; set; }
    [JsonPropertyName("stream_options")] public QwenStreamOptions? StreamOptions { get; set; }
}

internal class QwenMessage
{
    [JsonPropertyName("role")] public string Role { get; set; } = "";
    /// <summary>多态 content：文本消息为 string，视觉消息为 QwenContentPart[]。</summary>
    [JsonPropertyName("content")] public object? Content { get; set; }
    [JsonPropertyName("reasoning_content")] public string? ReasoningContent { get; set; }
    [JsonPropertyName("tool_call_id")] public string? ToolCallId { get; set; }
    [JsonPropertyName("tool_calls")] public QwenToolCall[]? ToolCalls { get; set; }
}

internal class QwenContentPart
{
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("text")] public string? Text { get; set; }
    [JsonPropertyName("image_url")] public QwenImageUrl? ImageUrl { get; set; }
}

internal class QwenImageUrl
{
    [JsonPropertyName("url")] public string Url { get; set; } = "";
}

internal class QwenTool
{
    [JsonPropertyName("type")] public string Type { get; set; } = "function";
    [JsonPropertyName("function")] public JsonElement FunctionSchema { get; set; }
}

internal class QwenToolCall
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("type")] public string Type { get; set; } = "function";
    [JsonPropertyName("function")] public QwenToolCallFunction? Function { get; set; }
}

internal class QwenToolCallFunction
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("arguments")] public string? Arguments { get; set; }
}

internal class QwenChatResponse
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("choices")] public QwenChoice[]? Choices { get; set; }
    [JsonPropertyName("usage")] public QwenUsage? Usage { get; set; }
}

internal class QwenChoice
{
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("message")] public QwenResponseMessage? Message { get; set; }
    [JsonPropertyName("finish_reason")] public string? FinishReason { get; set; }
}

internal class QwenResponseMessage
{
    [JsonPropertyName("role")] public string? Role { get; set; }
    [JsonPropertyName("content")] public string? Content { get; set; }
    [JsonPropertyName("reasoning_content")] public string? ReasoningContent { get; set; }
    [JsonPropertyName("tool_calls")] public QwenToolCall[]? ToolCalls { get; set; }
}

internal class QwenUsage
{
    [JsonPropertyName("prompt_tokens")] public int PromptTokens { get; set; }
    [JsonPropertyName("completion_tokens")] public int CompletionTokens { get; set; }
    [JsonPropertyName("total_tokens")] public int TotalTokens { get; set; }
    [JsonPropertyName("completion_tokens_details")] public QwenCompletionTokensDetails? CompletionTokensDetails { get; set; }
}

internal class QwenCompletionTokensDetails
{
    [JsonPropertyName("reasoning_tokens")] public int ReasoningTokens { get; set; }
}

internal class QwenStreamOptions
{
    [JsonPropertyName("include_usage")] public bool IncludeUsage { get; set; }
}

// ==================== Qwen 流式 API JSON 模型 ====================

internal class QwenStreamChunk
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("choices")] public QwenStreamChoice[]? Choices { get; set; }
    [JsonPropertyName("usage")] public QwenUsage? Usage { get; set; }
}

internal class QwenStreamChoice
{
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("delta")] public QwenStreamDelta? Delta { get; set; }
    [JsonPropertyName("finish_reason")] public string? FinishReason { get; set; }
}

internal class QwenStreamDelta
{
    [JsonPropertyName("content")] public string? Content { get; set; }
    [JsonPropertyName("reasoning_content")] public string? ReasoningContent { get; set; }
    [JsonPropertyName("tool_calls")] public QwenStreamToolCall[]? ToolCalls { get; set; }
}

internal class QwenStreamToolCall
{
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("function")] public QwenToolCallFunction? Function { get; set; }
}
