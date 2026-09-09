namespace Orange.Ams.Tools;

/// <summary>
/// 工具加载器注册表（I2）——按 ToolSourceType 注册 IToolLoader 实例。
/// 本次为空（无 loader 实现），元数据 Load() 对未注册类型返回"未加载"。
/// createTool 时注册 Script/Assembly loader 即完成接通。
/// </summary>
public static class ToolLoaderRegistry
{
    private static readonly Dictionary<ToolSourceType, IToolLoader> s_loaders = new();
    private static readonly Lock s_lock = new();

    /// <summary>注册指定类型的加载器（重复注册抛异常）。</summary>
    public static void Register(ToolSourceType type, IToolLoader loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        lock (s_lock)
        {
            if (s_loaders.ContainsKey(type))
                throw new InvalidOperationException($"ToolSourceType '{type}' 已注册 loader");
            s_loaders[type] = loader;
        }
    }

    /// <summary>按类型获取加载器；未注册返回 null。</summary>
    public static IToolLoader? Get(ToolSourceType type)
    {
        lock (s_lock)
        {
            return s_loaders.TryGetValue(type, out var loader) ? loader : null;
        }
    }

    /// <summary>清空注册表（测试隔离用）。</summary>
    public static void Clear()
    {
        lock (s_lock)
        {
            s_loaders.Clear();
        }
    }
}
