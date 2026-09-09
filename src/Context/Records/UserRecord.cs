namespace Orange.Ams.Context.Records;

using Orange.Ams.Editing;
using Orange.Ams.Tools;

/// <summary>用户消息记录。实现 IExternallyEditable 暴露 Content 供外部编辑（ADR 0033）。</summary>
public sealed class UserRecord : ConversationRecord, IExternallyEditable
{
    public UserRecord(string id, string content, DateTime createdAt, string ownerRoleId = "UserInput")
        : base(id, AuthorRole.User, content, ownerRoleId, createdAt) { }

    /// <inheritdoc />
    public EditSnapshotWriter WriteSnapshot()
    {
        var w = new EditSnapshotWriter();
        w.WriteType("UserRecord");
        w.Write("content", Content);
        return w;
    }

    /// <inheritdoc />
    public void ApplySnapshot(EditSnapshotReader reader)
    {
        Content = reader.Read<string>("content");
    }

    public override Message ToMessage()
    {
        var fragment = new Fragment(Id, Content);
        var message = new Message(Id, AuthorRole.User, new[] { fragment });
        message.Tags.Add(ToolTags.User);
        return message;
    }
}
