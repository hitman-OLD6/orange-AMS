using System.Collections.Concurrent;

using Orange.Ams.Definitions.BuiltIn;

namespace Orange.Ams;

/// <summary>
/// 框架级后端定义注册表——全局静态注册表，持有所有预定义 BackendDefinition。
/// 不是 agent 级模块，不从 AgentOptions 注入。
/// 静态构造函数自动注册 SubAgentBackend（常驻）。
/// </summary>
public static class BackendDefinitionRegistry
{
    private static readonly ConcurrentDictionary<string, BackendDefinition> _definitions = new();

    static BackendDefinitionRegistry()
    {
        // 框架预置 SubAgentBackend
        Register(SubAgentBackendDefinition.Instance);
        // 框架预置 InternalDelegationBackend（同 agent 内 role 切换）
        Register(InternalDelegationBackendDefinition.Instance);
        // 框架预置 GrillBackend（grill 模式委托后端）
        Register(GrillBackendDefinition.Instance);
        // 框架预置 ProjectPlannerBackend（多阶段委托后端）
        Register(ProjectPlannerBackendDefinition.Instance);
        // 框架预置 TestProjectPlannerBackend（测试项目规划者多阶段委托后端）
        Register(TestProjectPlannerBackendDefinition.Instance);
        // 框架预置 McpEnhancedBackend（MCP 增强后端，继承 SubAgentBackend）
        Register(McpEnhancedBackendDefinition.Instance);
    }

    /// <summary>注册后端类型定义。重复注册同 TypeId 会覆盖。</summary>
    public static void Register(BackendDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _definitions[definition.TypeId] = definition;
    }

    /// <summary>按 TypeId 查询后端类型定义。找不到返回 null。</summary>
    public static BackendDefinition? Get(string typeId)
    {
        ArgumentException.ThrowIfNullOrEmpty(typeId);
        return _definitions.TryGetValue(typeId, out var definition) ? definition : null;
    }

    /// <summary>获取所有已注册的后端类型定义。</summary>
    public static IReadOnlyList<BackendDefinition> GetAll()
    {
        return _definitions.Values.ToList().AsReadOnly();
    }
}
