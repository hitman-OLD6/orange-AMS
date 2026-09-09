using System.Text.Json;

using Orange.Ams.Tools;

namespace Orange.Ams.Context.Records;

/// <summary>工具结果记录（ConversationModule 内部）。</summary>
public sealed class ToolResultRecord : ConversationRecord
{
    /// <summary>工具调用 ID（与 ToolCallRecord.ToolCallId 配对）。</summary>
    public string ToolCallId { get; }

    /// <summary>结果 JSON。</summary>
    public string ResultJson { get; }

    /// <summary>执行状态（ADR 0024：从 ToolResult.Status 传入）。</summary>
    public ToolResultStatus Status { get; }

    public ToolResultRecord(string id, string toolCallId, string resultJson, ToolResultStatus status, DateTime createdAt, string ownerRoleId = "")
        : base(id, AuthorRole.Tool, resultJson, ownerRoleId, createdAt)
    {
        ToolCallId = toolCallId ?? throw new ArgumentNullException(nameof(toolCallId));
        ResultJson = resultJson ?? throw new ArgumentNullException(nameof(resultJson));
        Status = status;
    }

    /// <summary>创建内容替换的副本（Content 即 ResultJson，保留 Id、ToolCallId、Status 等）。</summary>
    public ToolResultRecord WithContent(string newContent) =>
        new(Id, ToolCallId, newContent, Status, CreatedAt, OwnerRoleId);

    public override Message ToMessage()
    {
        // 决策 94：ToMessage 只产出消息自身数据（ToolCallId 字段），不是协议折叠
        // ADR 0024：JSON 内容包含 status 字段
        var fragment = new Fragment(Id, ResultJson);
        var message = new Message(Id, AuthorRole.Tool, new[] { fragment }, null, ToolCallId);
        message.Tags.Add(ToolTags.ToolResult);
        return message;
    }
}
