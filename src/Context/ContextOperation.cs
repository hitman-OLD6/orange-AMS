namespace Orange.Ams;

/// <summary>
/// 上下文操作抽象基类。所有操作包含目标 Section。
/// </summary>
public abstract class ContextOperation
{
    /// <summary>目标 Section 名称。</summary>
    public string Section { get; }

    /// <summary>创建上下文操作。</summary>
    protected ContextOperation(string section)
    {
        Section = section;
    }
}

// ── 基础操作（按 BuildId 定位）──

/// <summary>注入操作：向指定 Section 注入一条条目。</summary>
public sealed class InjectOperation : ContextOperation
{
    /// <summary>要注入的条目。</summary>
    public ContainerEntry Entry { get; }

    /// <summary>创建注入操作。</summary>
    public InjectOperation(string section, ContainerEntry entry)
        : base(section)
    {
        Entry = entry;
    }
}

/// <summary>替换操作：替换指定 BuildId 的条目。</summary>
public sealed class ReplaceOperation : ContextOperation
{
    /// <summary>目标条目的 BuildId。</summary>
    public string TargetBuildId { get; }

    /// <summary>替换后的新条目。</summary>
    public ContainerEntry NewEntry { get; }

    /// <summary>创建替换操作。</summary>
    public ReplaceOperation(string section, string targetBuildId, ContainerEntry newEntry)
        : base(section)
    {
        TargetBuildId = targetBuildId;
        NewEntry = newEntry;
    }
}

/// <summary>删除操作：删除指定 BuildId 的条目。</summary>
public sealed class RemoveOperation : ContextOperation
{
    /// <summary>目标条目的 BuildId。</summary>
    public string TargetBuildId { get; }

    /// <summary>创建删除操作。</summary>
    public RemoveOperation(string section, string targetBuildId)
        : base(section)
    {
        TargetBuildId = targetBuildId;
    }
}

/// <summary>前插操作：在指定 BuildId 条目之前插入。</summary>
public sealed class InsertBeforeOperation : ContextOperation
{
    /// <summary>定位目标条目的 BuildId。</summary>
    public string TargetBuildId { get; }

    /// <summary>要插入的条目。</summary>
    public ContainerEntry Entry { get; }

    /// <summary>创建前插操作。</summary>
    public InsertBeforeOperation(string section, string targetBuildId, ContainerEntry entry)
        : base(section)
    {
        TargetBuildId = targetBuildId;
        Entry = entry;
    }
}

/// <summary>后插操作：在指定 BuildId 条目之后插入。</summary>
public sealed class InsertAfterOperation : ContextOperation
{
    /// <summary>定位目标条目的 BuildId。</summary>
    public string TargetBuildId { get; }

    /// <summary>要插入的条目。</summary>
    public ContainerEntry Entry { get; }

    /// <summary>创建后插操作。</summary>
    public InsertAfterOperation(string section, string targetBuildId, ContainerEntry entry)
        : base(section)
    {
        TargetBuildId = targetBuildId;
        Entry = entry;
    }
}

// ── Tag 定位变体 ──

/// <summary>按 Tag 替换操作。</summary>
public sealed class ReplaceByTagOperation : ContextOperation
{
    /// <summary>目标 Tag。</summary>
    public string TargetTag { get; }

    /// <summary>替换后的新条目。</summary>
    public ContainerEntry NewEntry { get; }

    /// <summary>创建按 Tag 替换操作。</summary>
    public ReplaceByTagOperation(string section, string targetTag, ContainerEntry newEntry)
        : base(section)
    {
        TargetTag = targetTag;
        NewEntry = newEntry;
    }
}

/// <summary>按 Tag 删除操作。</summary>
public sealed class RemoveByTagOperation : ContextOperation
{
    /// <summary>目标 Tag。</summary>
    public string TargetTag { get; }

    /// <summary>创建按 Tag 删除操作。</summary>
    public RemoveByTagOperation(string section, string targetTag)
        : base(section)
    {
        TargetTag = targetTag;
    }
}

/// <summary>按 Tag 前插操作。</summary>
public sealed class InsertBeforeByTagOperation : ContextOperation
{
    /// <summary>定位目标 Tag。</summary>
    public string TargetTag { get; }

    /// <summary>要插入的条目。</summary>
    public ContainerEntry Entry { get; }

    /// <summary>创建按 Tag 前插操作。</summary>
    public InsertBeforeByTagOperation(string section, string targetTag, ContainerEntry entry)
        : base(section)
    {
        TargetTag = targetTag;
        Entry = entry;
    }
}

/// <summary>按 Tag 后插操作。</summary>
public sealed class InsertAfterByTagOperation : ContextOperation
{
    /// <summary>定位目标 Tag。</summary>
    public string TargetTag { get; }

    /// <summary>要插入的条目。</summary>
    public ContainerEntry Entry { get; }

    /// <summary>创建按 Tag 后插操作。</summary>
    public InsertAfterByTagOperation(string section, string targetTag, ContainerEntry entry)
        : base(section)
    {
        TargetTag = targetTag;
        Entry = entry;
    }
}

// ── 片段级操作（Fragment-level Operations）──

/// <summary>Record 编辑动作。</summary>
public enum EditAction
{
    Replace,
    Remove
}

/// <summary>Record 编辑指令。</summary>
public readonly record struct RecordEdit(string RecordId, EditAction Action, string? NewContent);

/// <summary>替换指定 record 的内容（按 recordId 强类型访问）。</summary>
public sealed class ReplaceRecordOperation : ContextOperation
{
    public string TargetBuildId { get; }
    public string RecordId { get; }
    public string NewContent { get; }

    public ReplaceRecordOperation(string section, string targetBuildId, string recordId, string newContent)
        : base(section)
    {
        TargetBuildId = targetBuildId;
        RecordId = recordId;
        NewContent = newContent;
    }
}

/// <summary>删除指定 record（按 recordId 强类型访问）。</summary>
public sealed class RemoveRecordOperation : ContextOperation
{
    public string TargetBuildId { get; }
    public string RecordId { get; }

    public RemoveRecordOperation(string section, string targetBuildId, string recordId)
        : base(section)
    {
        TargetBuildId = targetBuildId;
        RecordId = recordId;
    }
}

/// <summary>按 Tag 替换 record 的内容。</summary>
public sealed class ReplaceRecordByTagOperation : ContextOperation
{
    public string TargetTag { get; }
    public string RecordTag { get; }
    public string NewContent { get; }

    public ReplaceRecordByTagOperation(string section, string targetTag, string recordTag, string newContent)
        : base(section)
    {
        TargetTag = targetTag;
        RecordTag = recordTag;
        NewContent = newContent;
    }
}

/// <summary>按 Tag 删除 record。</summary>
public sealed class RemoveRecordByTagOperation : ContextOperation
{
    public string TargetTag { get; }
    public string RecordTag { get; }

    public RemoveRecordByTagOperation(string section, string targetTag, string recordTag)
        : base(section)
    {
        TargetTag = targetTag;
        RecordTag = recordTag;
    }
}
