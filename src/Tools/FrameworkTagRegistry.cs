namespace Orange.Ams.Tools;

/// <summary>
/// 框架限定标签表（I5）——白名单注册表，约束合法标签。
/// 标签须先注册才合法；框架内包（basis/ams）标签默认已注册（框架启动时）。
/// 外部包声明标签时校验（不在表内拒绝注册包）；Role 声明标签宽松校验（警告+忽略）。
/// </summary>
public static class FrameworkTagRegistry
{
    private static readonly HashSet<string> s_tags = new();
    private static readonly Lock s_lock = new();

    /// <summary>注册合法标签（重复注册幂等）。</summary>
    public static void RegisterTag(string tag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        lock (s_lock)
        {
            s_tags.Add(tag);
        }
    }

    /// <summary>批量注册标签。</summary>
    public static void RegisterTags(IEnumerable<string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        lock (s_lock)
        {
            foreach (var tag in tags)
                s_tags.Add(tag);
        }
    }

    /// <summary>标签是否已注册（合法）。</summary>
    public static bool IsValidTag(string tag) => s_tags.Contains(tag);

    /// <summary>全部已注册标签快照。</summary>
    public static IReadOnlyList<string> GetAllTags()
    {
        lock (s_lock)
        {
            return s_tags.ToList().AsReadOnly();
        }
    }

    /// <summary>清空注册表（测试隔离用）。</summary>
    public static void Clear()
    {
        lock (s_lock)
        {
            s_tags.Clear();
        }
    }
}
