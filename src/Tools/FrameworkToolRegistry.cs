namespace Orange.Ams.Tools;

/// <summary>
/// 框架全局注册表--框架级全局静态注册表（静态类）。
/// 持有所有框架级全局静态工具的 ToolFunction 实例。框架启动时由 ToolReflectionScanner 扫描静态工具类并注册。
/// Agent 构造时从此注册表全量拉取工具注册到自身 ToolRegistryModule。
/// 与 RoleDefinitionRegistry / DelegationTypeRegistry 同属框架级全局静态注册表模式。
/// </summary>
public static class FrameworkToolRegistry
{
    private static readonly Dictionary<string, ToolFunction> s_tools = new();
    private static readonly Lock s_lock = new();

    /// <summary>注册工具，重复名抛 InvalidOperationException。</summary>
    public static void Register(ToolFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        lock (s_lock)
        {
            if (s_tools.ContainsKey(function.Name))
                throw new InvalidOperationException($"工具 '{function.Name}' 已注册到 FrameworkToolRegistry");
            s_tools[function.Name] = function;
        }
    }

    /// <summary>批量注册工具，重复名按现有规则抛 InvalidOperationException。</summary>
    public static void RegisterRange(IEnumerable<ToolFunction> functions)
    {
        ArgumentNullException.ThrowIfNull(functions);
        foreach (var function in functions)
            Register(function);
    }

    /// <summary>按名查询，未找到返回 null。</summary>
    public static ToolFunction? Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (s_lock)
        {
            return s_tools.TryGetValue(name, out var func) ? func : null;
        }
    }

    /// <summary>返回全部工具快照（ToList 防外部修改）。</summary>
    public static IReadOnlyList<ToolFunction> GetAll()
    {
        lock (s_lock)
        {
            return s_tools.Values.ToList().AsReadOnly();
        }
    }

    /// <summary>清空注册表（测试隔离用；生产路径 ToolBindingService.Rebind 重建业务工具时也调用）。</summary>
    public static void Clear()
    {
        lock (s_lock)
        {
            s_tools.Clear();
        }
    }
}
