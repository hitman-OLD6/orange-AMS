namespace Orange.Ams.AiService;

/// <summary>
/// AI 响应——IAiServiceClient.SendAsync 的返回值，纯响应数据。
/// </summary>
public sealed class AiResponse
{
    /// <summary>实际使用的服务 ID（client 返回时为 null，由 AiService.SendAsync 覆盖设置）。</summary>
    public string? UsedServiceId { get; set; }

    /// <summary>助手正文文本（可空）。</summary>
    public string? Content { get; }

    /// <summary>思考内容（独立于正文，不参与解析，可空）。</summary>
    public string? ThinkingContent { get; }

    /// <summary>工具调用列表。</summary>
    public IReadOnlyList<MessageToolCall>? ToolCalls { get; }

    /// <summary>Token 用量。</summary>
    public AiUsage? Usage { get; }

    public AiResponse(string? content, string? thinkingContent,
        IReadOnlyList<MessageToolCall>? toolCalls, AiUsage? usage)
    {
        Content = content;
        ThinkingContent = thinkingContent;
        ToolCalls = toolCalls;
        Usage = usage;
    }
}
