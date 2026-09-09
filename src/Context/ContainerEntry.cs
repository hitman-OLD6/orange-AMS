namespace Orange.Ams;

/// <summary>
/// 上下文条目抽象基类（允许继承）。对应用层消息的组织单元，不预设 Message 字段。
/// section 是操作类的属性，不是条目的属性——条目只是被注入的数据载体。
/// </summary>
public abstract class ContainerEntry
{
    /// <summary>条目构建标识。</summary>
    public string BuildId { get; }

    /// <summary>
    /// 创建上下文条目。
    /// </summary>
    protected ContainerEntry(string buildId)
    {
        BuildId = buildId;
    }

    /// <summary>提取该条目包裹的消息列表（统一消息提取，多态分发）。</summary>
    public abstract IReadOnlyList<Message> ToMessages();

    /// <summary>
    /// 应用 record 级编辑。基类默认实现忽略编辑直接返回自身。
    /// 子类（如 ParseResultEntry）可覆写实现拆分-修改-合并逻辑。
    /// </summary>
    /// <param name="edits">要应用的 record 编辑指令列表。</param>
    /// <returns>编辑后的 ContainerEntry 列表（0 个=完全删除，1 个=替换，多个=展开）。</returns>
    public virtual IReadOnlyList<ContainerEntry> ApplyRecordEdits(IReadOnlyList<RecordEdit> edits)
    {
        return new[] { this }.AsReadOnly();
    }
}
