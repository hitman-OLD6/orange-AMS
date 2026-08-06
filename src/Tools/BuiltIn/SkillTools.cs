using Orange.Ams.Mcp;
using Orange.Ams.Skills;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// Skill 直接加载工具集 -- ListSkills / ReadSkill / CloseSkill。
/// ListSkills 调用前触发 SkillRegistry.Scanner 扫描（保证列表最新）。
/// </summary>
[ToolPackage("ams")]
public static class SkillTools
{
    [ToolFunction("列出所有可用的 Skill（文件型 + MCP 型）。调用前自动扫描 skill 目录保证最新。")]
    public static async Task<object> ListSkills(ToolCallContext context, CancellationToken ct = default)
    {
        try
        {
            // 调用前扫描 skill 目录，保证列表反映最新内容
            if (SkillRegistry.Scanner is { } scanner)
            {
                await scanner.ScanAsync().ConfigureAwait(false);
            }

            var list = new List<object>();

            // 文件型 Skill（全局注册表）
            foreach (var s in SkillRegistry.GetAll())
            {
                list.Add(new
                {
                    skillId = s.SkillId,
                    name = s.Name,
                    description = s.Description,
                    source = s.Source.ToString().ToLowerInvariant(),
                    path = ToWorkspaceRelativePath(context, s)
                });
            }

            // MCP 型 Skill（Agent 级 McpConnectionModule）
            var connModule = context.Agent.GetModule<McpConnectionModule>();
            if (connModule is not null)
            {
                foreach (var p in connModule.GetPrompts())
                {
                    list.Add(new
                    {
                        skillId = p.SkillId,
                        name = p.Name,
                        description = p.Description,
                        source = "mcp",
                        path = (string?)null
                    });
                }
            }

            return new { skillCount = list.Count, skills = list };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"列出 Skill 失败: {ex.Message}");
        }
    }

    [ToolFunction("打开 Skill 窗口，将技能全文注入上下文（document 区开头，按读取顺序）。可读取 skills 目录内任意文件：注册条目用 skillId（如 git-workflow），辅助文件用相对路径（如 git-workflow/reference 或 git-workflow/scripts/verify.py）。一次性全文阅读，无需调整。用完后用 CloseSkill 关闭。")]
    public static async Task<object> ReadSkill(
        [ToolParameter("Skill 标识（skillId；注册条目如 git-workflow，或 skills 目录内辅助文件相对路径）")] string skillId,
        ToolCallContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // 经共享注入方法打开（文件型优先注册表缓存，MCP 型经 GetPromptAsync）
            var opened = await SkillRegistry.LoadIntoAgentAsync(context.Agent, skillId, cancellationToken)
                .ConfigureAwait(false);
            if (!opened)
            {
                var existing = context.Agent.GetModules<SkillModule>().FirstOrDefault(m => m.SkillId == skillId);
                if (existing is not null)
                    return new { success = true, message = $"Skill '{skillId}' 已打开", skillId, name = existing.SkillName };

                // 辅助文件读取：skills 目录内未注册文件（reference.md / 脚本等），一次性注入
                var resourcePath = await TryOpenSkillResourceAsync(context.Agent, skillId, cancellationToken)
                    .ConfigureAwait(false);
                if (resourcePath is not null)
                {
                    var resourceModule = context.Agent.GetModules<SkillModule>().First(m => m.SkillId == skillId);
                    var rel = Path.GetRelativePath(context.Agent.Config!.WorkspaceRoot, resourcePath).Replace('\\', '/');
                    return new
                    {
                        success = true,
                        message = $"Skill 资源 '{skillId}' 已打开",
                        skillId,
                        name = resourceModule.SkillName,
                        contentLength = resourceModule.FormattedContent.Length,
                        path = rel
                    };
                }

                return ToolResult.Error(context.ToolCallId, $"Skill 不存在: {skillId}");
            }

            var module = context.Agent.GetModules<SkillModule>().First(m => m.SkillId == skillId);
            var fileEntry = SkillRegistry.Get(skillId) as FileSkillEntry;
            return new
            {
                success = true,
                message = $"Skill '{skillId}' 已打开",
                skillId,
                name = module.SkillName,
                contentLength = module.FormattedContent.Length,
                path = fileEntry is not null
                    ? Path.GetRelativePath(context.Agent.Config!.WorkspaceRoot, fileEntry.FilePath).Replace('\\', '/')
                    : null
            };
        }
        catch (OperationCanceledException)
        {
            return ToolResult.Timeout(context.ToolCallId, $"读取 Skill '{skillId}' 超时或被取消。");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"读取 Skill '{skillId}' 失败: {ex.Message}");
        }
    }

    [ToolFunction("关闭 Skill 窗口，从上下文移除技能内容。")]
    public static object CloseSkill(
        [ToolParameter("Skill 标识（skillId）")] string skillId,
        ToolCallContext context)
    {
        try
        {
            var agent = context.Agent;
            var module = agent.GetModules<SkillModule>().FirstOrDefault(m => m.SkillId == skillId);
            if (module is null)
                return ToolResult.Error(context.ToolCallId, $"Skill 窗口不存在: {skillId}");

            agent.ToolRegistry!.UnregisterVisibilityContributor(module);
            agent.ContextManager!.UnregisterContributor(module);
            agent.RemoveModule(module);

            return new { success = true, message = $"Skill '{skillId}' 已关闭", skillId };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"关闭 Skill '{skillId}' 失败: {ex.Message}");
        }
    }

    /// <summary>将 skill 条目的文件路径转为相对工作区路径（统一 / 分隔符）；MCP 型返回 null。</summary>
    private static string? ToWorkspaceRelativePath(ToolCallContext context, SkillEntry entry)
    {
        if (entry is FileSkillEntry { FilePath: { Length: > 0 } filePath })
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            return Path.GetRelativePath(workspaceRoot, filePath).Replace('\\', '/');
        }
        return null;
    }

    /// <summary>skill 辅助文件大小上限（防大文件污染上下文）。</summary>
    private const long MaxSkillResourceSize = 256 * 1024;

    /// <summary>
    /// 读取 skills 目录内辅助文件并注册为 SkillModule（一次性注入，位置由 document section 决定，按读取顺序排列）。
    /// 带防路径穿越校验；仅限文本（大小上限 + 可解码校验）。返回文件绝对路径；失败返回 null。
    /// </summary>
    private static async Task<string?> TryOpenSkillResourceAsync(Agent agent, string skillId, CancellationToken ct)
    {
        if (!SkillPathHelper.IsValidSkillId(skillId))
            return null;
        var skillsDir = SkillPathHelper.GetSkillsDir(agent);
        var filePath = SkillPathHelper.ResolveExistingSkillFile(skillsDir, skillId);
        if (filePath is null)
            return null;

        var info = new FileInfo(filePath);
        if (info.Length > MaxSkillResourceSize)
            return null;
        var raw = await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var content = SkillPathHelper.StripFrontMatter(raw);
        var name = Path.GetRelativePath(skillsDir, filePath).Replace('\\', '/');
        var module = new SkillModule(skillId, name, content);
        module.Register(agent);
        agent.ContextManager!.RegisterContributor(module);
        agent.ToolRegistry!.RegisterVisibilityContributor(module);
        return filePath;
    }
}
