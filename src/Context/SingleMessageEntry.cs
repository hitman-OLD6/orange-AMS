namespace Orange.Ams;

/// <summary>
/// 单消息条目——ContextOperationContainer 快捷方法所需的基础设施包装类型。
/// </summary>
public sealed class SingleMessageEntry : ContainerEntry
{
    /// <summary>包装的单条消息。</summary>
    public Message Message { get; }

    /// <summary>
    /// 创建单消息条目。
    /// </summary>
    public SingleMessageEntry(string buildId, Message message)
        : base(buildId)
    {
        Message = message;
    }

    public override IReadOnlyList<Message> ToMessages()
    {
        return new[] { Message }.AsReadOnly();
    }
}
