using System.Collections.Concurrent;

namespace Orange.Ams;

/// <summary>
/// 框架级汇报定义注册表——全局静态注册表，持有所有预定义 ReportDefinition。
/// 不是 agent 级模块，不从 AgentOptions 注入。
/// 通用汇报（框架默认汇报，TypeId 见 CommonReportTypeIds）与引擎一起初始化，
/// 由 BuiltInDefinitions.RegisterAll() 显式注册（所有委托类型自动可用）。
/// 领域专属汇报由 DelegationDefinition.ReportDefinitionIds[] 声明后可见。
/// </summary>
public static class ReportDefinitionRegistry
{
    /// <summary>
    /// 通用汇报 TypeId 集合——"常驻"，所有委托类型自动可用。
    /// 区分框架默认汇报与外部资产汇报（外部资产汇报不入此集合）。
    /// </summary>
    public static readonly IReadOnlySet<string> CommonReportTypeIds = new HashSet<string>
    {
        "Success",
        "Failure",
        "Impossible",
        "CapabilityGap",
    };

    // M-1：_snapshot 为不可变快照（volatile 引用），ReplaceAll 构造新快照后单次赋值，
    // 读取端总是看到完整的字典（无"先 Clear 后 Add"的半空窗口）。
    private static volatile IReadOnlyDictionary<string, ReportDefinition> _snapshot = new ConcurrentDictionary<string, ReportDefinition>();
    private static readonly object _gate = new();

    /// <summary>注册汇报类型定义。重复注册同 TypeId 会覆盖。</summary>
    public static void Register(ReportDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        lock (_gate)
        {
            var next = new ConcurrentDictionary<string, ReportDefinition>(_snapshot)
            {
                [definition.TypeId] = definition,
            };
            _snapshot = next;
        }
    }

    /// <summary>按 TypeId 查询汇报类型定义。找不到返回 null。</summary>
    public static ReportDefinition? Get(string typeId)
    {
        ArgumentException.ThrowIfNullOrEmpty(typeId);
        return _snapshot.TryGetValue(typeId, out var definition) ? definition : null;
    }

    /// <summary>获取所有已注册的汇报类型定义。</summary>
    public static IReadOnlyList<ReportDefinition> GetAll()
    {
        return _snapshot.Values.ToList().AsReadOnly();
    }

    /// <summary>
    /// 获取指定白名单内的汇报类型定义 + 通用汇报（常驻）。
    /// </summary>
    /// <param name="reportTypeIds">专有汇报 TypeId 集合（来自 DelegationDefinition.ReportDefinitionIds[]）。</param>
    public static IReadOnlyList<ReportDefinition> GetVisible(IReadOnlyCollection<string>? reportTypeIds)
    {
        var result = new List<ReportDefinition>();

        // 通用汇报常驻（始终可见）
        result.AddRange(_snapshot.Values.Where(d => CommonReportTypeIds.Contains(d.TypeId)));

        // 专有汇报按白名单
        if (reportTypeIds is not null)
        {
            foreach (var id in reportTypeIds)
            {
                if (_snapshot.TryGetValue(id, out var def) && !CommonReportTypeIds.Contains(def.TypeId))
                    result.Add(def);
            }
        }

        return result.AsReadOnly();
    }

    /// <summary>清空所有已注册定义（仅测试用）。</summary>
    internal static void Clear()
    {
        lock (_gate)
        {
            _snapshot = new ConcurrentDictionary<string, ReportDefinition>();
        }
    }

    /// <summary>原子替换全部定义（资产管理器重载用：先重建内置，再按序覆盖外部资产）。</summary>
    internal static void ReplaceAll(IEnumerable<ReportDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        lock (_gate)
        {
            var next = new ConcurrentDictionary<string, ReportDefinition>();
            foreach (var definition in definitions)
            {
                ArgumentNullException.ThrowIfNull(definition);
                next[definition.TypeId] = definition;
            }
            _snapshot = next;
        }
    }
}
