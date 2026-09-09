using System.Collections.Concurrent;
using Orange.Ams.Mcp;

namespace Orange.Ams.Skills;

/// <summary>
/// 框架级 Skill 注册表——全局静态注册表，持有文件型 + MCP 型 Skill 条目。
/// 与 DelegationTypeRegistry / BackendDefinitionRegistry / McpServerRegistry 并列。
/// 同时承载：SkillScanner 实例（框架注入，供 ListSkills 触发扫描）+ 共享 Skill 注入方法。
/// </summary>
public static class SkillRegistry
{
    private static readonly ConcurrentDictionary<string, SkillEntry> _entries = new();

    /// <summary>
    /// Skill 扫描器实例（框架初始化时注入，供工具触发扫描）。未注入时 null。
    /// </summary>
    public static SkillScanner? Scanner { get; set; }

    /// <summary>注册 Skill 条目。重复注册同 SkillId 会覆盖。</summary>
    public static void Register(SkillEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _entries[entry.SkillId] = entry;
    }

    /// <summary>按 SkillId 查询。找不到返回 null。</summary>
    public static SkillEntry? Get(string skillId)
    {
        ArgumentException.ThrowIfNullOrEmpty(skillId);
        return _entries.TryGetValue(skillId, out var entry) ? entry : null;
    }

    /// <summary>获取所有已注册 Skill。</summary>
    public static IReadOnlyList<SkillEntry> GetAll()
    {
        return _entries.Values.ToList().AsReadOnly();
    }

    /// <summary>按来源查询。</summary>
    public static IReadOnlyList<SkillEntry> GetBySource(SkillSource source)
    {
        return _entries.Values.Where(e => e.Source == source).ToList().AsReadOnly();
    }

    /// <summary>注销 Skill 条目。不存在静默返回。</summary>
    public static bool Unregister(string skillId)
    {
        ArgumentException.ThrowIfNullOrEmpty(skillId);
        return _entries.TryRemove(skillId, out _);
    }

    /// <summary>
    /// 将 Skill 注入到指定 Agent（窗口化 SkillModule 注册）。文件型从缓存/文件读取，MCP 型经 GetPromptAsync。
    /// 已打开且缓存有效则跳过（返回 false）；已打开但缓存失效（CacheInvalidated）→ 从源异步刷新缓存并清除标记（I4）。
    /// 共享方法：SkillTools / SubAgentBackendSystem / McpEnhancedBackendSystem 复用。
    /// </summary>
    /// <param name="agent">目标 Agent。</param>
    /// <param name="skillId">Skill 标识。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>是否成功打开/刷新（false = 已打开且缓存有效 / 不存在 / 失败）。</returns>
    public static async Task<bool> LoadIntoAgentAsync(Agent agent, string skillId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentException.ThrowIfNullOrEmpty(skillId);

        try
        {
            // 已打开：缓存失效则从源异步刷新，否则跳过
            var existing = agent.GetModules<SkillModule>().FirstOrDefault(m => m.SkillId == skillId);
            if (existing is not null)
            {
                if (!existing.CacheInvalidated)
                    return false;

                var refreshed = await ResolveSkillContentAsync(agent, skillId, ct).ConfigureAwait(false);
                if (refreshed is null)
                    return false;
                existing.CachedContent = refreshed.Value.Content;
                existing.SkillName = refreshed.Value.Name;
                existing.CacheInvalidated = false;
                return true;
            }

            // 未打开：拉取源 → 建立注入缓存 → 创建模块
            var resolved = await ResolveSkillContentAsync(agent, skillId, ct).ConfigureAwait(false);
            if (resolved is null)
                return false;

            var module = new SkillModule(skillId, resolved.Value.Name, resolved.Value.Content, agent.Role?.RoleId ?? "");
            module.Register(agent);
            agent.ContextManager!.RegisterContributor(module);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 从源解析 skill 内容（注入缓存正文 / 直接返回共用）。
    /// 来源 1：全局 SkillRegistry（文件型）——优先注册表缓存内容，缺省读文件 + 去 front matter。
    /// 来源 2：Agent 级 McpConnectionModule（MCP 型）——GetPromptAsync 动态拉取。
    /// 失败返回 null。internal：供 SkillTools 直接返回模式（ADR 0042）复用。
    /// </summary>
    internal static async Task<(string Content, string Name)?> ResolveSkillContentAsync(Agent agent, string skillId, CancellationToken ct)
    {
        var entry = Get(skillId);
        if (entry is FileSkillEntry fileEntry)
        {
            var content = fileEntry.Content;
            if (content is null)
            {
                content = await File.ReadAllTextAsync(fileEntry.FilePath, ct).ConfigureAwait(false);
                content = SkillPathHelper.StripFrontMatter(content);
            }
            return (content, fileEntry.Name);
        }

        if (entry is null)
        {
            // Agent 级 McpConnectionModule（MCP 型）
            var connModule = agent.GetModule<McpConnectionModule>();
            var mcpEntry = connModule?.FindPrompt(skillId);
            if (mcpEntry is null)
                return null;

            var mcpClient = mcpEntry.McpClientRef as ModelContextProtocol.Client.McpClient;
            if (mcpClient is null)
                return null;

            var result = await mcpClient.GetPromptAsync(mcpEntry.PromptName, null, cancellationToken: ct)
                .ConfigureAwait(false);
            return (ExtractPromptText(result), mcpEntry.Name);
        }

        return null;
    }

    /// <summary>解析 GetPromptResult 文本（MCP 型）。</summary>
    private static string ExtractPromptText(ModelContextProtocol.Protocol.GetPromptResult result)
    {
        if (result.Messages is null || result.Messages.Count == 0)
            return "";

        var parts = new List<string>();
        foreach (var msg in result.Messages)
        {
            if (msg.Content is not null)
            {
                var text = msg.Content.GetType().GetProperty("Text")?.GetValue(msg.Content) as string;
                if (!string.IsNullOrEmpty(text))
                    parts.Add(text);
            }
        }
        return string.Join("\n", parts);
    }
}
