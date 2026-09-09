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

    /// <summary>
    /// 结束原因（服务商原始值，如 "length"/"stop"/"tool_calls"）。可空。
    /// "length" 表示因 max_tokens 达到上限而截断（[响应截断]，见 CONTEXT）。
    /// 由 client 从 choice.finish_reason 读取填入，供上层（ReplyParseSystem/RunFlowSystem）检测[思考截断]。
    /// </summary>
    public string? FinishReason { get; }

    public AiResponse(string? content, string? thinkingContent,
        IReadOnlyList<MessageToolCall>? toolCalls, AiUsage? usage, string? finishReason = null)
    {
        Content = content;
        ThinkingContent = thinkingContent;
        ToolCalls = toolCalls;
        Usage = usage;
        FinishReason = finishReason;
    }
}
