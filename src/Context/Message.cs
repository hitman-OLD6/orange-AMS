namespace Orange.Ams;

/// <summary>
/// 消息——片段的有序列表与消息级元数据。sealed 纯数据值，差异由 owner 模块表达。
/// </summary>
public sealed class Message
{
    /// <summary>消息唯一标识。</summary>
    public string Id { get; }

    /// <summary>消息作者角色。</summary>
    public AuthorRole Author { get; }

    /// <summary>消息中的片段列表。</summary>
    public IReadOnlyList<Fragment> Fragments { get; }

    /// <summary>所属模块引用，null 表示无归属。</summary>
    public IModule? Owner { get; internal set; }

    /// <summary>消息标签集合——表达消息类型区别（如 "tool_call"/"tool_result"/"assistant"/"user"）。</summary>
    public HashSet<string> Tags { get; }

    /// <summary>工具调用列表（仅 Author=Assistant 时有值）。</summary>
    public IReadOnlyList<MessageToolCall>? ToolCalls { get; }

    /// <summary>工具调用 ID（仅 Author=Tool 时有值，与对应的 assistant 消息的 ToolCalls 中的 Id 配对）。</summary>
    public string? ToolCallId { get; }

    /// <summary>思考内容（仅 Author=Assistant 时有值。DeepSeek thinking 模式下 tool call 轮次必须传回 API）。</summary>
    public string? ReasoningContent { get; internal set; }

    /// <summary>
    /// 创建消息（兼容构造，ToolCalls/ToolCallId 默认 null）。
    /// </summary>
    public Message(string id, AuthorRole author, IReadOnlyList<Fragment> fragments)
        : this(id, author, fragments, null, null) { }

    /// <summary>
    /// 创建消息（完整构造）。
    /// </summary>
    public Message(string id, AuthorRole author, IReadOnlyList<Fragment> fragments,
        IReadOnlyList<MessageToolCall>? toolCalls, string? toolCallId)
    {
        Id = id;
        Author = author;
        Fragments = fragments;
        Tags = new HashSet<string>();
        ToolCalls = toolCalls;
        ToolCallId = toolCallId;
    }
}
