namespace Orange.Ams.Context;

using Orange.Ams.Context.Records;

/// <summary>
/// 上下文注入条目——包裹单个 UserRecord 的独立注入条目类型。
/// 承载非对话轮次的注入内容（如委托/汇报、skill 窗口），author 恒为 user。
/// 与用户输入类同构但语义独立：构建时由模块直接注入，不存入 ConversationModule._entries、
/// 不持久化，不参与连续 UserInputEntry 合并。ownerID（Record.OwnerRoleId）在写入/创建时快照，
/// 不随 role 切换漂移。由 RecordPostProcessModule 按通用 Role 可见性机制统一过滤。
/// </summary>
public sealed class ContextInjectionEntry : ContainerEntry
{
    /// <summary>包裹的注入内容记录（UserRecord，OwnerRoleId 即 ownerID）。</summary>
    public UserRecord Record { get; }

    /// <summary>消息 tag（如 "delegation-report"/"skill-window"），供后处理按 tag 路由 handler。空串表示无 tag。</summary>
    public string Tag { get; }

    /// <summary>
    /// 创建上下文注入条目。
    /// </summary>
    /// <param name="buildId">条目构建标识。</param>
    /// <param name="record">注入内容记录（author=user，OwnerRoleId 即 ownerID）。</param>
    /// <param name="tag">消息 tag（可选，如 "delegation-report"/"skill-window"）。</param>
    public ContextInjectionEntry(string buildId, UserRecord record, string? tag = null)
        : base(buildId)
    {
        Record = record ?? throw new ArgumentNullException(nameof(record));
        Tag = tag ?? "";
    }

    /// <summary>转换为单条消息列表（user 作者 + 附加 Tag）。</summary>
    public override IReadOnlyList<Message> ToMessages()
    {
        var message = Record.ToMessage();
        if (Tag.Length > 0)
            message.Tags.Add(Tag);
        return new[] { message }.AsReadOnly();
    }

    /// <summary>
    /// 应用 record 级编辑。Replace 修改 Content（原地），Remove 返回空列表（entry 完全删除）。
    /// 仅处理 RecordId == Record.Id 的编辑。
    /// </summary>
    public override IReadOnlyList<ContainerEntry> ApplyRecordEdits(IReadOnlyList<RecordEdit> edits)
    {
        foreach (var edit in edits)
        {
            if (edit.RecordId is null || edit.RecordId != Record.Id) continue;

            switch (edit.Action)
            {
                case EditAction.Replace:
                    Record.Content = edit.NewContent ?? "";
                    break;
                case EditAction.Remove:
                    return Array.Empty<ContainerEntry>();
            }
        }
        return new[] { (ContainerEntry)this };
    }
}
