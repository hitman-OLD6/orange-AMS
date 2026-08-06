using System.Text.Json.Nodes;

using Orange.Ams.Skills;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams.Mcp;

/// <summary>
/// MCP 连接管理模块 -- 普通模块，管理 Agent 级的 MCP Server 连接 + MCP Prompts。
/// 实现 IToolVisibilityContributor（可见性贡献者）和 IToolProvider（工具提供者）。
/// 工具存储在内部 _tools 字典中，不再注册到 ToolRegistryModule。
/// </summary>
public sealed class McpConnectionModule : ModuleBase, IToolVisibilityContributor, IToolProvider
{
    private readonly List<McpServerConnection> _connections = new();
    private readonly Dictionary<string, ToolFunction> _tools = new();
    private readonly Lock _toolsLock = new();
    private readonly List<McpSkillEntry> _prompts = new();

    /// <summary>读档恢复的 serverId 列表（从存档恢复，供 ReconnectAsync 重连使用）。</summary>
    private List<string> _archivedServerIds = new();

    public IReadOnlyList<McpServerConnection> Connections => _connections.AsReadOnly();

    internal void AddConnection(McpServerConnection connection, IEnumerable<ToolFunction> tools)
    {
        _connections.Add(connection);
        lock (_toolsLock)
        {
            foreach (var tool in tools)
                _tools[tool.Name] = tool;
        }
    }

    internal void RemoveConnection(McpServerConnection connection, IEnumerable<string> toolNames)
    {
        _connections.Remove(connection);
        lock (_toolsLock)
        {
            foreach (var name in toolNames)
                _tools.Remove(name);
        }
    }

    internal bool HasConnections => _connections.Count > 0;

    /// <summary>添加 MCP Prompt 条目（Agent 级注册）。</summary>
    internal void AddPrompt(McpSkillEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _prompts.Add(entry);
    }

    /// <summary>移除指定 Server 的全部 Prompt 条目。</summary>
    internal void RemovePromptsByServer(string serverId)
    {
        _prompts.RemoveAll(p => p.ServerId == serverId);
    }

    /// <summary>获取所有 MCP Prompt 条目。</summary>
    public IReadOnlyList<McpSkillEntry> GetPrompts() => _prompts.AsReadOnly();

    /// <summary>按 SkillId 查找 MCP Prompt 条目。找不到返回 null。</summary>
    public McpSkillEntry? FindPrompt(string skillId)
    {
        return _prompts.FirstOrDefault(p => p.SkillId == skillId);
    }

    // ===== IToolVisibilityContributor =====

    public IReadOnlyCollection<string> GetVisibleTools()
    {
        lock (_toolsLock)
        {
            return _tools.Count > 0 ? _tools.Keys.ToArray() : Array.Empty<string>();
        }
    }

    public IReadOnlyCollection<string> GetExcludedTools() => Array.Empty<string>();

    // ===== IToolProvider =====

    public ToolFunction? GetTool(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_toolsLock)
        {
            return _tools.TryGetValue(name, out var func) ? func : null;
        }
    }

    public IReadOnlyList<ToolFunction> GetAllTools()
    {
        lock (_toolsLock)
        {
            return _tools.Values.ToList().AsReadOnly();
        }
    }

    // ===== 生命周期 =====

    protected internal override void OnDestroy()
    {
        foreach (var conn in _connections)
        {
            try { _ = conn.DisposeAsync().AsTask(); } catch { }
        }
        _connections.Clear();
        lock (_toolsLock) { _tools.Clear(); }
        _prompts.Clear();
    }

    // ===== 归档/读档 =====

    /// <inheritdoc />
    /// <remarks>持久化已连接 serverId 列表（网络连接对象不序列化，读档后经 ReconnectAsync 重连）。</remarks>
    protected override void WriteArchive(ArchiveWriter writer)
    {
        var serverIds = new JsonArray();
        foreach (var conn in _connections)
            serverIds.Add(conn.ServerId);
        writer.Write("serverIds", serverIds);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        _archivedServerIds.Clear();
        if (reader.ReadArray("serverIds") is { } arr)
        {
            foreach (var item in arr)
            {
                if (item?.GetValue<string>() is { } id)
                    _archivedServerIds.Add(id);
            }
        }
    }

    /// <summary>
    /// 读档后重连所有已归档的 MCP Server。重连失败不抛异常（日志告警 + 跳过），不阻塞 Agent 恢复。
    /// </summary>
    internal async Task ReconnectAsync(CancellationToken ct = default)
    {
        foreach (var serverId in _archivedServerIds)
        {
            try
            {
                await McpLoader.LoadAsync(Owner!, serverId, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[McpConnectionModule] MCP Server '{serverId}' 重连失败: {ex.GetType().Name}: {ex.Message}");
            }
        }
        // 重连完成后清空，避免重复重连
        _archivedServerIds.Clear();
    }

    /// <summary>是否有待重连的 MCP Server（读档后 ReconnectAsync 调用前为 true）。</summary>
    internal bool HasPendingReconnect => _archivedServerIds.Count > 0;
}
