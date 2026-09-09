using System.Collections.Concurrent;

namespace Orange.Ams;

/// <summary>
/// 框架级委托类型注册表——全局静态注册表，持有所有预定义 DelegationDefinition。
/// 不是 agent 级模块，不从 AgentOptions 注入。由宿主程序（Playground）在启动时注册预定义委托类型。
/// Agent 通过委托发现工具间接感知委托类型（名称、描述、Schema），不直接看见 Role。
/// </summary>
public static class DelegationTypeRegistry
{
    // M-1：_snapshot 为不可变快照（volatile 引用），ReplaceAll 构造新快照后单次赋值，
    // 读取端总是看到完整的字典（无"先 Clear 后 Add"的半空窗口）。
    private static volatile IReadOnlyDictionary<string, DelegationDefinition> _snapshot = new ConcurrentDictionary<string, DelegationDefinition>();
    private static readonly object _gate = new();

    /// <summary>注册委托类型定义。重复注册同 TypeId 会覆盖。</summary>
    public static void Register(DelegationDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        lock (_gate)
        {
            var next = new ConcurrentDictionary<string, DelegationDefinition>(_snapshot)
            {
                [definition.TypeId] = definition,
            };
            _snapshot = next;
        }
    }

    /// <summary>按 TypeId 查询委托类型定义。找不到返回 null。</summary>
    public static DelegationDefinition? Get(string typeId)
    {
        ArgumentException.ThrowIfNullOrEmpty(typeId);
        return _snapshot.TryGetValue(typeId, out var definition) ? definition : null;
    }

    /// <summary>获取所有已注册的委托类型定义。</summary>
    public static IReadOnlyList<DelegationDefinition> GetAll()
    {
        return _snapshot.Values.ToList().AsReadOnly();
    }

    /// <summary>
    /// 获取指定白名单内可见的委托类型定义。
    /// </summary>
    /// <param name="allowedDelegationTypes">允许的委托类型 TypeId 集合（来自 RoleDefinition.AllowedDelegationTypes）。</param>
    public static IReadOnlyList<DelegationDefinition> GetVisible(IReadOnlyCollection<string> allowedDelegationTypes)
    {
        ArgumentNullException.ThrowIfNull(allowedDelegationTypes);
        return _snapshot.Values
            .Where(d => allowedDelegationTypes.Contains(d.TypeId))
            .ToList()
            .AsReadOnly();
    }

    /// <summary>清空所有已注册定义（仅测试用）。</summary>
    internal static void Clear()
    {
        lock (_gate)
        {
            _snapshot = new ConcurrentDictionary<string, DelegationDefinition>();
        }
    }

    /// <summary>原子替换全部定义（资产管理器重载用：先重建内置，再按序覆盖外部资产）。</summary>
    internal static void ReplaceAll(IEnumerable<DelegationDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        lock (_gate)
        {
            var next = new ConcurrentDictionary<string, DelegationDefinition>();
            foreach (var definition in definitions)
            {
                ArgumentNullException.ThrowIfNull(definition);
                next[definition.TypeId] = definition;
            }
            _snapshot = next;
        }
    }
}
