using System.Text.Json;

using Orange.Ams.Tools;

namespace Orange.Ams.Tools;

/// <summary>工具注册表机制--可见性聚合 + 工具查询出口。</summary>
public sealed class ToolRegistrySystem(ToolRegistryModule registry, Agent owner) : SystemBase(registry, owner)
{
    /// <summary>
    /// 获取当前可见的工具集合（原始工具，不注入协议参数）。
    /// 白名单并集 - 黑名单并集：基线默认全不可见，可见集 = 所有贡献者白名单的并集，减去所有贡献者黑名单的并集。
    /// 空集贡献 = 不贡献（弃权），非空集 = 叠加。无贡献者 -> 空集（无可见工具）。
    /// RoleModule 贡献三白名单（AllowedToolNames ∪ AllowedPackages ∪ AllowedTags）作基线白名单；
    /// McpConnectionModule/DynamicToolModule 叠加 MCP/动态包工具；ReportExtractionModule 黑名单没收。
    /// 简化模型：不再注入 layer 协议参数--同一次回复的所有 tool_call 共享同一个 auto layer。
    /// ADR 0041：工具表缓存——首次构建后缓存，仅低频失效事件（工具注册/注销、provider 变更、
    /// 可见性贡献者注册/注销、Role 切换、工具没收激活/解除）经 <see cref="InvalidateVisibleToolsCache"/> 重建。
    /// </summary>
    public IReadOnlyList<ToolFunction> GetVisibleTools()
    {
        // ADR 0042（I1-a）：惰性冻结文件窗口启用开关——首次可见性计算时从最终合并配置拉取，
        // 此后 agent 生命周期内不变（配置 reload / role 切换不改变工具表）。
        registry.EnsureFileWindowEnabled();

        if (_visibleToolsCache is null)
            _visibleToolsCache = GetRawVisibleTools();
        return _visibleToolsCache;
    }

    /// <summary>
    /// ADR 0041：工具表缓存失效。由 ToolRegistryModule 在工具注册/注销、provider 注册/注销、
    /// 可见性贡献者注册/注销时自动调用；Role 切换（RoleSwitchSystem）与工具没收（ReportExtractionModule）显式调用。
    /// </summary>
    public void InvalidateVisibleToolsCache() => _visibleToolsCache = null;

    /// <summary>工具表缓存（ADR 0041）。null = 未构建。</summary>
    private IReadOnlyList<ToolFunction>? _visibleToolsCache;

#if false
    // ═══════════════════════════════════════════
    //  封存：layer 协议参数注入（简化模型已移除）
    //  原逻辑：为每个工具注入 layer 参数供 LLM 指定层级分组，支持多 layer 并发完成。
    //  简化后：同一次回复的所有 tool_call 共享同一 auto layer，全部完成后再启动流程。
    // ═══════════════════════════════════════════

    /// <summary>
    /// 获取当前可见的工具集合（包装副本，含 layer 协议参数）。
    /// </summary>
    public IReadOnlyList<ToolFunction> GetVisibleTools_WithLayerParam()
    {
        var rawTools = GetRawVisibleTools();
        if (rawTools.Count == 0)
            return rawTools;

        // 注入 layer 参数返回副本（async_exec 跳过--其 layer 是业务参数，ADR 0026）
        return rawTools.Select(InjectProtocolParams).ToList().AsReadOnly();
    }

    /// <summary>
    /// 注入 layer 协议参数到工具副本（ADR 0026：if_wait 已废弃；async_exec 跳过--其 layer 是业务参数）。
    /// </summary>
    private static ToolFunction InjectProtocolParams(ToolFunction original)
    {
        // async_exec 跳过协议参数注入（ADR 0026：其 layer 参数是业务参数，由方法签名接收）
        if (original.Name == "async_exec")
            return original;

        var newParams = original.Parameters
            .Append(new ToolParameter("layer", "工具调用的层级分组，用语义化词/短语命名。同 layer 的工具可供 async_exec 引用标记异步。未指定时自动分配", typeof(string), isRequired: false))
            .ToArray();
        return original.WithParameters(newParams);
    }
#endif

    /// <summary>
    /// 获取原始可见工具（不含 layer 参数）。
    /// 白名单并集 - 黑名单并集：可见集 = 所有贡献者白名单的并集，减去所有贡献者黑名单的并集。
    /// 黑名单为全局跨贡献者排除--任一贡献者的黑名单可排除其他贡献者白名单贡献的工具。
    /// 无贡献者 -> 空。
    /// </summary>
    private IReadOnlyList<ToolFunction> GetRawVisibleTools()
    {
        var allTools = registry.GetAllToolsFromAllProviders();
        var contributors = registry.GetVisibilityContributors();

        // 无贡献者：基线默认全不可见 -> 空集
        if (contributors.Count == 0)
            return Array.Empty<ToolFunction>().AsReadOnly();

        // 白名单并集
        var visibleNames = new HashSet<string>();
        foreach (var contributor in contributors)
        {
            foreach (var name in contributor.GetVisibleTools())
                visibleNames.Add(name);
        }

        // 黑名单差集：从白名单并集中删掉所有贡献者黑名单中出现的工具名
        var excludedNames = new HashSet<string>();
        foreach (var contributor in contributors)
        {
            foreach (var name in contributor.GetExcludedTools())
                excludedNames.Add(name);
        }
        visibleNames.ExceptWith(excludedNames);

        // ADR 0042：按冻结的 FileWindowEnabled 包级排除被禁用的阅读包——true 排除 file-read（直接阅读）、
        // false 排除 file-window（窗口化）。拆包后两包各只含单一阅读机制，包级排除粒度与语义完全对应。
        var disabledReadPackage = registry.FileWindowEnabled
            ? ToolRegistryModule.DirectReadPackage
            : ToolRegistryModule.WindowReadPackage;

        return allTools
            .Where(t => visibleNames.Contains(t.Name) && t.Package != disabledReadPackage)
            .ToList().AsReadOnly();
    }
}
