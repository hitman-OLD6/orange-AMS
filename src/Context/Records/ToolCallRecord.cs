using System.Text.Json;

using Orange.Ams.Tools;

namespace Orange.Ams.Context.Records;

/// <summary>工具调用记录（ConversationModule 内部）。</summary>
public sealed class ToolCallRecord : ConversationRecord
{
    /// <summary>工具调用 ID。</summary>
    public string ToolCallId { get; }

    /// <summary>函数名。</summary>
    public string FunctionName { get; }

    /// <summary>参数 JSON。</summary>
    public string ArgumentsJson { get; }

    public ToolCallRecord(string id, string toolCallId, string functionName, string argumentsJson, DateTime createdAt, string ownerRoleId = "")
        : base(id, AuthorRole.Assistant, argumentsJson, ownerRoleId, createdAt)
    {
        ToolCallId = toolCallId ?? throw new ArgumentNullException(nameof(toolCallId));
        FunctionName = functionName ?? throw new ArgumentNullException(nameof(functionName));
        ArgumentsJson = argumentsJson ?? throw new ArgumentNullException(nameof(argumentsJson));
    }

    /// <summary>创建内容替换的副本（Content 即 ArgumentsJson，保留 Id、ToolCallId、FunctionName 等）。</summary>
    public ToolCallRecord WithContent(string newContent) =>
        new(Id, ToolCallId, FunctionName, newContent, CreatedAt, OwnerRoleId);

    public override Message ToMessage()
    {
        // 决策 94：ToMessage 只产出消息自身数据（ToolCalls 字段），不是协议折叠
        var fragment = new Fragment(Id, ArgumentsJson);
        var toolCalls = new[] { new MessageToolCall(ToolCallId, FunctionName, ArgumentsJson) };
        var message = new Message(Id, AuthorRole.Assistant, new[] { fragment }, toolCalls, null);
        message.Tags.Add(ToolTags.ToolCall);
        return message;
    }
}
