using Orange.Ams.Mcp;
using Orange.Ams.Tools;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// MCP 直接加载工具集 -- LoadMcpServer / UnloadMcpServer。
/// 加载/卸载逻辑委托给 <see cref="McpLoader"/>。
/// </summary>
[ToolPackage("mcp")]
public static class McpTools
{
    [ToolFunction("加载 MCP Server 连接，将其提供的工具注册到当前 Agent。返回可用工具列表。适合小任务场景，大型任务请使用 AssistedDelivery 委托。")]
    public static async Task<object> LoadMcpServer(
        [ToolParameter("MCP Server 标识（如 'filesystem'）")] string serverId,
        ToolCallContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await McpLoader.LoadAsync(context.Agent, serverId, cancellationToken).ConfigureAwait(false);
            return new
            {
                success = result.Success,
                message = result.Message,
                serverId = result.ServerId,
                toolCount = result.ToolCount,
                tools = result.Tools.Select(t => new { name = t.Name, description = t.Description })
            };
        }
        catch (OperationCanceledException)
        {
            return ToolResult.Timeout(context.ToolCallId, $"加载 MCP Server '{serverId}' 超时或被取消。");
        }
        catch (Exception ex)
        {
            var detail = ex.ToString();
            if (detail.Length > 800) detail = detail[..800] + "...";
            return ToolResult.Error(context.ToolCallId, $"加载 MCP Server '{serverId}' 失败: {ex.Message}\n详情: {detail}");
        }
    }

    [ToolFunction("卸载 MCP Server 连接，从当前 Agent 移除其工具并释放连接。")]
    public static object UnloadMcpServer(
        [ToolParameter("MCP Server 标识")] string serverId,
        ToolCallContext context)
    {
        try
        {
            McpLoader.Unload(context.Agent, serverId);
            return new
            {
                success = true,
                message = $"MCP Server '{serverId}' 已卸载",
                serverId
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"卸载 MCP Server '{serverId}' 失败: {ex.Message}");
        }
    }

    [ToolFunction("列出所有已注册的 MCP Server 及其加载状态。返回每个 Server 的 ID、名称、传输方式和当前 Agent 是否已加载。")]
    public static object ListMcpServers(ToolCallContext context)
    {
        try
        {
            var allConfigs = McpServerRegistry.GetAll();
            var connModule = context.Agent.GetModule<McpConnectionModule>();
            var loadedIds = connModule is not null
                ? new HashSet<string>(connModule.Connections.Select(c => c.ServerId))
                : new HashSet<string>();

            var servers = allConfigs.Select(c =>
            {
                var isLoaded = loadedIds.Contains(c.ServerId);
                var loadedTools = isLoaded && connModule is not null
                    ? connModule.Connections
                        .Where(conn => conn.ServerId == c.ServerId)
                        .SelectMany(_ => connModule.GetVisibleTools()
                            .Where(t => t.StartsWith($"{c.ServerId}_")))
                        .Count()
                    : 0;

                return new
                {
                    serverId = c.ServerId,
                    name = c.Name,
                    transport = c.Transport.ToString().ToLowerInvariant(),
                    loaded = isLoaded,
                    loadedToolCount = isLoaded ? loadedTools : (int?)null,
                    command = c.Command,
                    url = c.Url
                };
            }).ToArray();

            return new
            {
                success = true,
                totalServers = servers.Length,
                loadedCount = servers.Count(s => s.loaded),
                servers
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"列出 MCP Server 失败: {ex.Message}");
        }
    }
}
