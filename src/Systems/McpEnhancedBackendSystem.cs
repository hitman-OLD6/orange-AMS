using System.Text.Json.Nodes;

using Orange.Ams.Mcp;
using Orange.Ams.Skills;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// MCP 增强后端 System -- 继承 SubAgentBackendSystem，覆写 virtual hook 自动加载 MCP/Skill。
/// Pattern 2（通用拓展委托）：从 DelegationJson 解析 McpServerIds/SkillIds。
/// Pattern 3（专用委托）：从 Module.PreloadedMcpServerIds（config 填充）获取。
/// </summary>
public sealed class McpEnhancedBackendSystem : SubAgentBackendSystem
{
    private McpEnhancedBackendModule Module => (McpEnhancedBackendModule)Host;

    public McpEnhancedBackendSystem(McpEnhancedBackendModule host, Agent owner) : base(host, owner) { }

    /// <summary>
    /// 子 Agent 就绪后加载 MCP Server 和 Skill。
    /// </summary>
    protected override async Task OnChildAgentReadyAsync(Agent childAgent, CancellationToken ct)
    {
        // Pattern 2 路径：Module.PreloadedMcpServerIds 为空时从 DelegationJson 解析
        if (Module.PreloadedMcpServerIds is null or { Length: 0 } ||
            Module.PreloadedSkillIds is null or { Length: 0 })
        {
            var (parsedMcpIds, parsedSkillIds) = ParseDelegationJson(Module.DelegationJson);
            if (Module.PreloadedMcpServerIds is null or { Length: 0 })
                Module.PreloadedMcpServerIds = parsedMcpIds;
            if (Module.PreloadedSkillIds is null or { Length: 0 })
                Module.PreloadedSkillIds = parsedSkillIds;
        }

        // 加载 MCP Server
        if (Module.PreloadedMcpServerIds is { Length: > 0 } mcpIds)
        {
            foreach (var serverId in mcpIds)
            {
                try
                {
                    await McpLoader.LoadAsync(childAgent, serverId, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    var detail = ex.ToString();
                    if (detail.Length > 1200) detail = detail[..1200] + "...";
                    Console.Error.WriteLine($"[McpEnhancedBackend] 预装 MCP Server '{serverId}' 失败: {detail}");
                }
            }
        }

        // 预装 Skill
        if (Module.PreloadedSkillIds is { Length: > 0 } skillIds)
        {
            foreach (var skillId in skillIds)
            {
                try
                {
                    await LoadSkillAsync(childAgent, skillId, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[McpEnhancedBackend] 预装 Skill '{skillId}' 失败: {ex.Message}");
                }
            }
        }
    }

    /// <summary>
    /// 子 Agent 从归档恢复后重建 MCP 连接。
    /// SkillModule 已从归档恢复，不需重新加载。
    /// </summary>
    protected override async Task OnChildAgentRestoredAsync(Agent childAgent, CancellationToken ct)
    {
        if (Module.PreloadedMcpServerIds is not { Length: > 0 } mcpIds)
            return;

        foreach (var serverId in mcpIds)
        {
            try
            {
                await McpLoader.LoadAsync(childAgent, serverId, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[McpEnhancedBackend] 重建 MCP Server '{serverId}' 连接失败: {ex.Message}");
            }
        }
    }

    // ═══════════════════════════════════════════
    //  内部方法
    // ═══════════════════════════════════════════

    /// <summary>
    /// 从 DelegationJson 解析 McpServerIds 和 SkillIds（Pattern 2 路径）。
    /// </summary>
    private static (string[]? mcpIds, string[]? skillIds) ParseDelegationJson(string json)
    {
        try
        {
            var node = JsonNode.Parse(json);
            if (node is null)
                return (null, null);

            string[]? mcpIds = null;
            string[]? skillIds = null;

            if (node["mcpServerIds"] is JsonArray mcpArray)
                mcpIds = mcpArray.Select(v => v?.GetValue<string>() ?? "").Where(s => !string.IsNullOrEmpty(s)).ToArray();

            if (node["skillIds"] is JsonArray skillArray)
                skillIds = skillArray.Select(v => v?.GetValue<string>() ?? "").Where(s => !string.IsNullOrEmpty(s)).ToArray();

            return (mcpIds, skillIds);
        }
        catch
        {
            return (null, null);
        }
    }

    /// <summary>
    /// 预装 Skill 到子 Agent：文件型从 SkillRegistry 读取，MCP 型从 McpConnectionModule 获取。
    /// </summary>
    private static async Task LoadSkillAsync(Agent childAgent, string skillId, CancellationToken ct)
    {
        // 检查是否已打开
        var existing = childAgent.GetModules<SkillModule>().FirstOrDefault(m => m.SkillId == skillId);
        if (existing is not null)
            return;

        string content;
        string name;

        // 来源 1：全局 SkillRegistry（文件型）
        var entry = SkillRegistry.Get(skillId);
        if (entry is FileSkillEntry fileEntry)
        {
            content = await File.ReadAllTextAsync(fileEntry.FilePath, ct).ConfigureAwait(false);
            name = fileEntry.Name;
        }
        else
        {
            // 来源 2：Agent 级 McpConnectionModule（MCP 型）
            var connModule = childAgent.GetModule<McpConnectionModule>();
            var mcpEntry = connModule?.FindPrompt(skillId);
            if (mcpEntry is null)
            {
                Console.Error.WriteLine($"[McpEnhancedBackend] Skill '{skillId}' 不存在（文件型和 MCP 型均未找到）");
                return;
            }

            var mcpClient = mcpEntry.McpClientRef as ModelContextProtocol.Client.McpClient;
            if (mcpClient is null)
            {
                Console.Error.WriteLine($"[McpEnhancedBackend] MCP Skill '{skillId}' 的 Server 连接不可用");
                return;
            }

            var result = await mcpClient.GetPromptAsync(mcpEntry.PromptName, null, cancellationToken: ct)
                .ConfigureAwait(false);
            content = ExtractPromptText(result);
            name = mcpEntry.Name;
        }

        // 去掉 YAML front matter
        content = StripFrontMatter(content);

        var module = new SkillModule(skillId, name, content);
        module.Register(childAgent);
        childAgent.ContextManager!.RegisterContributor(module);
        childAgent.ToolRegistry!.RegisterVisibilityContributor(module);
    }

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

    private static string StripFrontMatter(string content)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            content, @"^---\s*\n.*?\n---\s*\n?",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        return match.Success ? content[match.Length..] : content;
    }
}
