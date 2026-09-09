using Orange.Ams.Skills;
using Orange.Ams.Tools;

namespace Orange.Ams.Mcp;

/// <summary>
/// MCP 加载器 -- 共享静态类，封装 MCP Server 加载/卸载逻辑。
/// 直接加载工具（LoadMcpServer/UnloadMcpServer）和委托后端 hook 都调用。
/// </summary>
public static class McpLoader
{
    /// <summary>
    /// 加载 MCP Server 到指定 Agent：连接 -> 注册工具 -> 注册 Prompts -> 投影 Resources。
    /// </summary>
    /// <returns>加载结果（工具列表摘要）。</returns>
    public static async Task<McpLoadResult> LoadAsync(Agent agent, string serverId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentException.ThrowIfNullOrEmpty(serverId);

        var config = McpServerRegistry.Get(serverId)
            ?? throw new InvalidOperationException($"MCP Server 不存在: {serverId}");

        // 查找/创建 Agent 的 McpConnectionModule
        var connModule = agent.GetModule<McpConnectionModule>();
        if (connModule is null)
        {
            connModule = new McpConnectionModule();
            connModule.Register(agent);
            agent.ToolRegistry!.RegisterProvider(connModule);
            agent.ToolRegistry!.RegisterVisibilityContributor(connModule);
        }

        // 已连接则返回
        var existing = connModule.Connections.FirstOrDefault(c => c.ServerId == serverId);
        if (existing is not null)
            return new McpLoadResult(true, $"MCP Server '{serverId}' 已连接", serverId, 0, new List<(string, string)>());

        // 建立连接
        var connection = await McpServerConnection.ConnectAsync(config, ct).ConfigureAwait(false);

        // 枚举并注册工具
        var mcpTools = await connection.Client.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false);
        var adapterList = new List<ToolFunction>();
        var toolDescs = new List<(string Name, string Description)>();

        // 工具名白名单（非空时仅注册白名单内工具，忽略大小写）
        var whitelist = config.ToolNames is { Length: > 0 }
            ? new HashSet<string>(config.ToolNames, StringComparer.OrdinalIgnoreCase)
            : null;

        foreach (var mcpTool in mcpTools)
        {
            if (whitelist is not null && !whitelist.Contains(mcpTool.Name))
                continue;

            var adapter = new McpToolAdapter(connection.Client, serverId, mcpTool);

            // InternalTools=true 时：连接可用但工具不注册到 McpConnectionModule（不可见不可执行，供编排型 AMS 工具内部调用）
            // InternalTools=false 时：adapter 加入 adapterList，注册到 McpConnectionModule
            if (!config.InternalTools)
            {
                adapterList.Add(adapter);
            }
            toolDescs.Add((adapter.Name, adapter.Description ?? ""));
        }

        connModule.AddConnection(connection, adapterList);

        // MCP Prompts -> Agent 级 McpConnectionModule
        try
        {
            var prompts = await connection.Client.ListPromptsAsync(cancellationToken: ct).ConfigureAwait(false);
            foreach (var prompt in prompts)
            {
                var skillId = $"{serverId}_{prompt.Name}";
                var entry = new McpSkillEntry(skillId, prompt.Name ?? skillId, prompt.Description ?? "", serverId, prompt.Name!, connection.Client);
                connModule.AddPrompt(entry);
            }
        }
        catch { /* Prompts 为可选能力，忽略错误 */ }

        // MCP Resources -> 目录文件
        try
        {
            await McpResourceProjector.ProjectResourcesAsync(connection.Client, serverId, agent.Config!.WorkspaceRoot, ct).ConfigureAwait(false);
        }
        catch { /* Resources 为可选能力，忽略错误 */ }

        return new McpLoadResult(true, $"MCP Server '{serverId}' 已加载，{adapterList.Count} 个工具可用", serverId, adapterList.Count, toolDescs);
    }

    /// <summary>
    /// 卸载 MCP Server：注销工具 -> 移除 Prompts -> 清理 Resources -> 释放连接。
    /// </summary>
    public static void Unload(Agent agent, string serverId)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentException.ThrowIfNullOrEmpty(serverId);

        var connModule = agent.GetModule<McpConnectionModule>();
        if (connModule is null || !connModule.HasConnections)
            throw new InvalidOperationException("当前没有加载任何 MCP Server。");

        var connection = connModule.Connections.FirstOrDefault(c => c.ServerId == serverId)
            ?? throw new InvalidOperationException($"MCP Server 未加载: {serverId}");

        // 注销工具（从 McpConnectionModule 查找，按 serverId. 前缀过滤，全名 = 包名.toolID）
        var toolNames = connModule.GetAllTools()
            .Where(t => t.Name.StartsWith($"{serverId}_"))
            .Select(t => t.Name)
            .ToList();

        connModule.RemoveConnection(connection, toolNames);

        // 清理 Prompts / Resources
        connModule.RemovePromptsByServer(serverId);
        McpResourceProjector.ClearResources(agent.Config!.WorkspaceRoot, serverId);

        // 释放连接
        _ = connection.DisposeAsync().AsTask();

        // 无连接残留时移除模块
        if (!connModule.HasConnections)
        {
            agent.ToolRegistry!.UnregisterProvider(connModule);
            agent.ToolRegistry!.UnregisterVisibilityContributor(connModule);
            agent.RemoveModule(connModule);
        }
    }
}

/// <summary>MCP 加载结果。</summary>
public sealed record McpLoadResult(
    bool Success,
    string Message,
    string ServerId,
    int ToolCount,
    IReadOnlyList<(string Name, string Description)> Tools);
