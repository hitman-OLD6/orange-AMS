namespace Orange.Ams.Context.Records;

using Orange.Ams.Tools;

/// <summary>对话记录--ConversationModule 内部的消息基类。</summary>
public abstract class ConversationRecord
{
    /// <summary>记录唯一标识（数据层 ID）。</summary>
    public string Id { get; }

    /// <summary>作者角色。</summary>
    public AuthorRole Author { get; }

    /// <summary>文本内容（普通消息用，工具消息为 JSON）。internal set 供 record 层 ApplySnapshot 回写（外部编辑，ADR 0033）。</summary>
    public string Content { get; internal set; }

    /// <summary>归属 RoleId（用户输入用 "UserInput" 特殊值）。</summary>
    public string OwnerRoleId { get; }

    /// <summary>生成时间戳（UTC）。运行时构造传 <see cref="DateTime.UtcNow"/>，读档时恢复归档值。</summary>
    public DateTime CreatedAt { get; }

    protected ConversationRecord(string id, AuthorRole author, string content, string ownerRoleId, DateTime createdAt)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Author = author ?? throw new ArgumentNullException(nameof(author));
        Content = content ?? throw new ArgumentNullException(nameof(content));
        OwnerRoleId = ownerRoleId ?? "";
        CreatedAt = createdAt;
    }

    /// <summary>转换为 sealed Message + 设置 Tags。</summary>
    public abstract Message ToMessage();
}
