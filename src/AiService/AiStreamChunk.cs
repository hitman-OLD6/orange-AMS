namespace Orange.Ams.AiService;

/// <summary>
/// 流式 chunk 类型——区分思考增量、正文增量、流结束。
/// </summary>
public enum AiStreamChunkType
{
    /// <summary>思考内容增量。</summary>
    Thinking,

    /// <summary>正文增量。</summary>
    Content,

    /// <summary>流结束，携带完整 AiResponse。</summary>
    Done,

    /// <summary>流重置——流中重试前发出，消费端应清空已显示内容后重新渲染。</summary>
    Reset
}

/// <summary>
/// AI 流式 chunk——流式传输的最小单位。
/// Thinking/Content 携带 Delta 增量文本，Done 携带完整 AiResponse。
/// </summary>
public sealed class AiStreamChunk
{
    /// <summary>chunk 类型。</summary>
    public AiStreamChunkType Type { get; }

    /// <summary>增量文本（Thinking/Content 时使用，Done 时为 null）。</summary>
    public string? Delta { get; }

    /// <summary>Token 用量（Done 时从 FinalResponse.Usage 提取，其他为 null）。</summary>
    public AiUsage? Usage { get; }

    /// <summary>完整响应（Done 时携带，其他为 null）。</summary>
    public AiResponse? FinalResponse { get; }

    private AiStreamChunk(AiStreamChunkType type, string? delta, AiUsage? usage, AiResponse? finalResponse)
    {
        Type = type;
        Delta = delta;
        Usage = usage;
        FinalResponse = finalResponse;
    }

    /// <summary>创建思考内容增量 chunk。</summary>
    public static AiStreamChunk Thinking(string delta) => new(AiStreamChunkType.Thinking, delta, null, null);

    /// <summary>创建正文增量 chunk。</summary>
    public static AiStreamChunk Content(string delta) => new(AiStreamChunkType.Content, delta, null, null);

    /// <summary>创建流结束 chunk，携带完整 AiResponse。</summary>
    public static AiStreamChunk Done(AiResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return new(AiStreamChunkType.Done, null, response.Usage, response);
    }

    /// <summary>创建流重置 chunk（流中重试前发出，消费端清空已显示内容）。</summary>
    public static AiStreamChunk Reset() => new(AiStreamChunkType.Reset, null, null, null);
}
