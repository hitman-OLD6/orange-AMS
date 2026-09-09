using System.Collections.Concurrent;

namespace Orange.Ams;

/// <summary>
/// 框架级 Role 定义注册表——全局静态注册表，持有所有预定义 RoleDefinition。
/// 不是 agent 级模块，不从 AgentOptions 注入。由宿主程序（Playground）在启动时注册预定义 Role。
/// 委托发起时由框架按 DelegationDefinition.BoundRoleId 查找 Role 定义并创建运行时 RoleModule。
/// </summary>
public static class RoleDefinitionRegistry
{
    // M-1：_snapshot 为不可变快照（volatile 引用），ReplaceAll 构造新快照后单次赋值，
    // 读取端总是看到完整的字典（无"先 Clear 后 Add"的半空窗口）。
    private static volatile IReadOnlyDictionary<string, RoleDefinition> _snapshot = new ConcurrentDictionary<string, RoleDefinition>();
    private static readonly object _gate = new();

    /// <summary>注册 Role 定义。重复注册同 RoleId 会覆盖。</summary>
    public static void Register(RoleDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        lock (_gate)
        {
            var next = new ConcurrentDictionary<string, RoleDefinition>(_snapshot)
            {
                [definition.RoleId] = definition,
            };
            _snapshot = next;
        }
    }

    /// <summary>按 RoleId 查询 Role 定义。找不到返回 null。</summary>
    public static RoleDefinition? Get(string roleId)
    {
        ArgumentException.ThrowIfNullOrEmpty(roleId);
        return _snapshot.TryGetValue(roleId, out var definition) ? definition : null;
    }

    /// <summary>获取所有已注册的 Role 定义。</summary>
    public static IReadOnlyList<RoleDefinition> GetAll()
    {
        return _snapshot.Values.ToList().AsReadOnly();
    }

    /// <summary>清空所有已注册定义（仅测试用）。</summary>
    internal static void Clear()
    {
        lock (_gate)
        {
            _snapshot = new ConcurrentDictionary<string, RoleDefinition>();
        }
    }

    /// <summary>原子替换全部定义（资产管理器重载用：先重建内置，再按序覆盖外部资产）。</summary>
    internal static void ReplaceAll(IEnumerable<RoleDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        lock (_gate)
        {
            var next = new ConcurrentDictionary<string, RoleDefinition>();
            foreach (var definition in definitions)
            {
                ArgumentNullException.ThrowIfNull(definition);
                next[definition.RoleId] = definition;
            }
            _snapshot = next;
        }
    }
}
