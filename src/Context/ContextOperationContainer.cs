namespace Orange.Ams;

/// <summary>
/// 上下文操作容器——持有操作列表，提供实例 Add 与静态快捷工厂方法。
/// </summary>
public sealed class ContextOperationContainer
{
    private readonly List<ContextOperation> _operations = new();

    /// <summary>当前容器中的操作列表（只读）。</summary>
    public IReadOnlyList<ContextOperation> Operations => _operations;

    /// <summary>向容器添加一条操作，返回自身以支持链式调用。</summary>
    public ContextOperationContainer Add(ContextOperation operation)
    {
        _operations.Add(operation);
        return this;
    }

    /// <summary>
    /// 在双对话 section（conversation / conversation-long）中查找指定 BuildId 的 InjectOperation，
    /// 返回其所在 section 名；未找到返回 null。供 FileWindow/Image/Audio/WindowFocus 定位注入用。
    /// </summary>
    public string? FindConversationSection(string targetBuildId)
    {
        foreach (var op in _operations)
        {
            if (op is InjectOperation inject
                && (inject.Section == "conversation" || inject.Section == "conversation-long")
                && inject.Entry.BuildId == targetBuildId)
            {
                return inject.Section;
            }
        }
        return null;
    }

    // ── 静态快捷工厂方法 ──

    /// <summary>创建包含单条 Inject 操作的容器。</summary>
    public static ContextOperationContainer Inject(string section, ContainerEntry entry)
    {
        var container = new ContextOperationContainer();
        container.Add(new InjectOperation(section, entry));
        return container;
    }

    /// <summary>将 Message 包装为 SingleMessageEntry 后创建 Inject 操作。</summary>
    public static ContextOperationContainer InjectMessage(string section, Message message)
    {
        var entry = new SingleMessageEntry(Guid.NewGuid().ToString(), message);
        return Inject(section, entry);
    }

    /// <summary>将 Fragment 包装为 Message → SingleMessageEntry 后创建 Inject 操作。</summary>
    public static ContextOperationContainer InjectFragment(string section, AuthorRole author, Fragment fragment)
    {
        var message = new Message(Guid.NewGuid().ToString(), author, new[] { fragment });
        return InjectMessage(section, message);
    }

    /// <summary>创建包含单条 ReplaceByTag 操作的容器。</summary>
    public static ContextOperationContainer ReplaceByTag(string section, string targetTag, ContainerEntry newEntry)
    {
        var container = new ContextOperationContainer();
        container.Add(new ReplaceByTagOperation(section, targetTag, newEntry));
        return container;
    }

    /// <summary>创建包含单条 RemoveByTag 操作的容器。</summary>
    public static ContextOperationContainer RemoveByTag(string section, string targetTag)
    {
        var container = new ContextOperationContainer();
        container.Add(new RemoveByTagOperation(section, targetTag));
        return container;
    }

    /// <summary>创建包含单条 InsertBeforeByTag 操作的容器。</summary>
    public static ContextOperationContainer InsertBeforeByTag(string section, string targetTag, ContainerEntry entry)
    {
        var container = new ContextOperationContainer();
        container.Add(new InsertBeforeByTagOperation(section, targetTag, entry));
        return container;
    }

    /// <summary>创建包含单条 InsertAfterByTag 操作的容器。</summary>
    public static ContextOperationContainer InsertAfterByTag(string section, string targetTag, ContainerEntry entry)
    {
        var container = new ContextOperationContainer();
        container.Add(new InsertAfterByTagOperation(section, targetTag, entry));
        return container;
    }
}
