namespace Orange.Ams;

/// <summary>
/// 纯数据容器——应用操作后产出的分段条目容器。
/// 持有 section→条目列表的分段结构，分区间按 SectionOrder 排列。
/// </summary>
public sealed class ContextContainer
{
    private readonly List<KeyValuePair<string, List<ContainerEntry>>> _sections;

    public ContextContainer(List<KeyValuePair<string, List<ContainerEntry>>> sections)
    {
        _sections = sections;
    }

    /// <summary>
    /// 按 section 顺序导出分段结构（section 名 → 条目列表），供诊断 dump 等只读场景使用。
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, IReadOnlyList<ContainerEntry>>> Sections
    {
        get
        {
            var result = new List<KeyValuePair<string, IReadOnlyList<ContainerEntry>>>(_sections.Count);
            foreach (var (section, entries) in _sections)
                result.Add(new KeyValuePair<string, IReadOnlyList<ContainerEntry>>(section, entries.AsReadOnly()));
            return result;
        }
    }

    /// <summary>按 section 顺序提取所有条目的 Message 列表。</summary>
    public IReadOnlyList<Message> ToMessages()
    {
        var messages = new List<Message>();
        foreach (var (_, entries) in _sections)
        {
            foreach (var entry in entries)
            {
                // 统一调用基类 ToMessages() 虚方法，多态分发
                messages.AddRange(entry.ToMessages());
            }
        }
        return messages;
    }
}
