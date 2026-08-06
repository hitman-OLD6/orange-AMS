using System.Collections.Concurrent;

namespace Orange.Ams.Mcp;

/// <summary>
/// 框架级 MCP Server 配置注册表 —— 全局静态注册表，持有所有已注册的 McpServerConfig。
/// 与 BackendDefinitionRegistry / SkillRegistry 并列。
/// 当前阶段 MCP Server 为硬编码挂载（启动时代码注册）。
/// </summary>
public static class McpServerRegistry
{
    private static readonly ConcurrentDictionary<string, McpServerConfig> _configs = new();

    /// <summary>注册 MCP Server 配置。重复注册同 ServerId 会覆盖。</summary>
    public static void Register(McpServerConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrEmpty(config.ServerId);
        _configs[config.ServerId] = config;
    }

    /// <summary>按 ServerId 查询配置。找不到返回 null。</summary>
    public static McpServerConfig? Get(string serverId)
    {
        ArgumentException.ThrowIfNullOrEmpty(serverId);
        return _configs.TryGetValue(serverId, out var config) ? config : null;
    }

    /// <summary>获取所有已注册的 Server 配置。</summary>
    public static IReadOnlyList<McpServerConfig> GetAll()
    {
        return _configs.Values.ToList().AsReadOnly();
    }

    /// <summary>注销 MCP Server 配置。</summary>
    public static bool Remove(string serverId)
    {
        ArgumentException.ThrowIfNullOrEmpty(serverId);
        return _configs.TryRemove(serverId, out _);
    }
}
