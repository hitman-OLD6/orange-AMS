using System.Text.Json;

using Orange.Ams.Tools;

namespace Orange.Ams.Tools;

/// <summary>工具注册表机制--可见性聚合 + 工具查询出口。</summary>
public sealed class ToolRegistrySystem(ToolRegistryModule registry, Agent owner) : SystemBase(registry, owner), IToolCatalogProvider
{
    /// <summary>
    /// 获取当前可见的工具集合（原始工具，不注入协议参数）。
    /// 白名单并集 - 黑名单并集：基线默认全不可见，可见集 = 所有贡献者白名单的并集，减去所有贡献者黑名单的并集。
    /// 空集贡献 = 不贡献（弃权），非空集 = 叠加。无贡献者 -> 空集（无可见工具）。
    /// RoleModule 贡献 AllowedToolNames 作基线白名单，FileWindowModule/DelegationBackendModule
    /// 在此基线上叠加贡献各自门控工具（Adjust+Close/LoadAgentArchive）。
    /// 简化模型：不再注入 layer 协议参数--同一次回复的所有 tool_call 共享同一个 auto layer。
    /// </summary>
    public IReadOnlyList<ToolFunction> GetVisibleTools()
    {
        return GetRawVisibleTools();
    }

    /// <summary>
    /// 构建工具目录文本（ADR 0039 工具 Schema 后置模式）。
    /// 内容：使用说明 + 可见工具的完整 function schema JSON + 末尾提示。
    /// 无可见工具时返回空字符串。不包含包装工具 call_tool 自身的 schema。
    /// </summary>
    public string BuildCatalog()
    {
        var visibleTools = GetVisibleTools();
        if (visibleTools.Count == 0)
            return string.Empty;

        var sb = new System.Text.StringBuilder();

        // 使用说明
        sb.AppendLine("你可以通过 call_tool 工具调用以下工具。调用时，toolid 指定工具名称，arguments 直接输入工具参数的顶层 JSON 对象（与常规 tool 调用一致，不要输入 JSON 字符串）。");
        sb.AppendLine();
        sb.AppendLine("可用工具：");
        sb.AppendLine();

        // 遍历可见工具，提取内层 function 对象 JSON
        foreach (var tool in visibleTools)
        {
            // FunctionSchema 格式为 {"type":"function","function":{...}}，提取内层 function 对象
            if (tool.FunctionSchema.TryGetProperty("function", out var functionObj))
            {
                sb.AppendLine(JsonSerializer.Serialize(functionObj, new JsonSerializerOptions { WriteIndented = true }));
                sb.AppendLine();
            }
        }

        // 末尾提示
        sb.AppendLine("以上为可用工具参考，无需回复此消息。");

        return sb.ToString();
    }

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

        return allTools.Where(t => visibleNames.Contains(t.Name)).ToList().AsReadOnly();
    }
}
