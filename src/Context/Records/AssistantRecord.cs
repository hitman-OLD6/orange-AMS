namespace Orange.Ams.Context.Records;

using Orange.Ams.Editing;
using Orange.Ams.Tools;

/// <summary>助手消息记录。实现 IExternallyEditable 暴露 Content/ThinkingContent 供外部编辑（ADR 0033）。</summary>
public sealed class AssistantRecord : ConversationRecord, IExternallyEditable
{
    /// <summary>思考内容（独立于正文，不参与 ToMessage/不回传 API，可空）。internal set 供 ApplySnapshot 回写（外部编辑，ADR 0033）。</summary>
    public string? ThinkingContent { get; internal set; }

    public AssistantRecord(string id, string content, DateTime createdAt, string? thinkingContent = null, string ownerRoleId = "")
        : base(id, AuthorRole.Assistant, content, ownerRoleId, createdAt)
    {
        ThinkingContent = thinkingContent;
    }

    /// <inheritdoc />
    public EditSnapshotWriter WriteSnapshot()
    {
        var w = new EditSnapshotWriter();
        w.WriteType("AssistantRecord");
        w.Write("content", Content);
        w.Write("thinkingContent", ThinkingContent ?? "");
        return w;
    }

    /// <inheritdoc />
    public void ApplySnapshot(EditSnapshotReader reader)
    {
        Content = reader.Read<string>("content");
        ThinkingContent = reader.Read<string>("thinkingContent");
    }

    /// <summary>创建内容替换的副本（保留 Id、CreatedAt、ThinkingContent、OwnerRoleId）。</summary>
    public AssistantRecord WithContent(string newContent) =>
        new(Id, newContent, CreatedAt, ThinkingContent, OwnerRoleId);

    public override Message ToMessage()
    {
        var fragment = new Fragment(Id, Content);
        var message = new Message(Id, AuthorRole.Assistant, new[] { fragment });
        message.Tags.Add(ToolTags.Assistant);
        message.ReasoningContent = ThinkingContent;
        return message;
    }
}
