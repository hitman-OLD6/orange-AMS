namespace Orange.Ams.Context;

using Orange.Ams.Context.Records;

/// <summary>
/// 用户输入类--UserRecord 的薄层包装，持有单个 UserRecord。
/// 覆写 ApplyRecordEdits 支持 record 级编辑（Replace/Remove），使压缩投影能应用到 UserInputEntry。
/// </summary>
public sealed class UserInputEntry : ContainerEntry
{
    /// <summary>包装的用户消息记录。</summary>
    public UserRecord Record { get; }

    public UserInputEntry(string buildId, UserRecord record)
        : base(buildId)
    {
        Record = record ?? throw new ArgumentNullException(nameof(record));
    }

    /// <summary>转换为单条消息列表。</summary>
    public override IReadOnlyList<Message> ToMessages()
    {
        return new[] { Record.ToMessage() }.AsReadOnly();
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
