using Orange.Ams.Mcp;
using Orange.Ams.Skills;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// Skill 直接加载工具集 -- ListSkills / ReadSkill / CloseSkill。
/// ListSkills 调用前触发 SkillRegistry.Scanner 扫描（保证列表最新）。
/// </summary>
[ToolPackage("skill")]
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

    [ToolFunction("读取 Skill 内容。文件窗口启用（enableFileWindow=true）时打开 Skill 窗口将全文注入上下文顶部（reference 区开头，按读取顺序）；禁用时直接返回技能全文（tool 返回值形式）。可读取 skills 目录内任意文件：注册条目用 skillId（如 git-workflow），辅助文件用相对路径（如 git-workflow/reference 或 git-workflow/scripts/verify.py）。用完后（窗口模式）用 CloseSkill 关闭。")]
    public static async Task<object> ReadSkill(
        [ToolParameter("Skill 标识（skillId；注册条目如 git-workflow，或 skills 目录内辅助文件相对路径）")] string skillId,
        ToolCallContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // ADR 0042：文件窗口启用开关——启用时走 SkillModule 顶部注入；禁用（默认）时直接返回 skill 内容（tool 返回值形式）
            if (context.Agent.ToolRegistry?.FileWindowEnabled != true)
                return await ReadSkillDirectAsync(skillId, context, cancellationToken).ConfigureAwait(false);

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
                        contentLength = resourceModule.CachedContent.Length,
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
                contentLength = module.CachedContent.Length,
                path = fileEntry is not null ? ToWorkspaceRelativePath(context, fileEntry) : null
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

            agent.ContextManager!.UnregisterContributor(module);
            agent.RemoveModule(module);

            return new { success = true, message = $"Skill '{skillId}' 已关闭", skillId };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"关闭 Skill '{skillId}' 失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 将 skill 条目的文件路径转为相对工作区路径（统一 / 分隔符）。
    /// MCP 型或跨层 skill（文件在工作区外，如 exe bundled/skills）返回 null——
    /// 跨层 skill 仅按 skillId 引用，不注入物理相对路径（路径边界裁定 2026-08-09 QI11-a）。
    /// </summary>
    private static string? ToWorkspaceRelativePath(ToolCallContext context, SkillEntry entry)
    {
        if (entry is FileSkillEntry { FilePath: { Length: > 0 } filePath })
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            if (!IsInsideWorkspace(workspaceRoot, filePath))
                return null;
            return Path.GetRelativePath(workspaceRoot, filePath).Replace('\\', '/');
        }
        return null;
    }

    /// <summary>校验 resolvedPath 位于 workspaceRoot 内（与 BasicTools.IsInsideWorkspace 同模式）。</summary>
    private static bool IsInsideWorkspace(string workspaceRoot, string resolvedPath)
    {
        var normalized = Path.GetFullPath(resolvedPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetFullPath(workspaceRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return normalized.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>skill 辅助文件大小上限（防大文件污染上下文）。</summary>
    private const long MaxSkillResourceSize = 256 * 1024;

    /// <summary>
    /// 直接返回 skill 内容（tool 返回值形式，不创建 SkillModule，ADR 0042）。
    /// 文件型/MCP 型经 SkillRegistry 解析；辅助文件（skills 目录内未注册文件）读文件 + 去 front matter。
    /// </summary>
    private static async Task<object> ReadSkillDirectAsync(string skillId, ToolCallContext context, CancellationToken ct)
    {
        // 1. 注册条目（文件型 / MCP 型）
        var resolved = await SkillRegistry.ResolveSkillContentAsync(context.Agent, skillId, ct).ConfigureAwait(false);
        if (resolved is { } r)
        {
            var entry = SkillRegistry.Get(skillId);
            return new
            {
                success = true,
                skillId,
                name = r.Name,
                content = r.Content,
                source = entry?.Source.ToString().ToLowerInvariant() ?? "unknown",
                mode = "direct",
            };
        }

        // 2. 辅助文件（skills 目录内未注册文件）
        var resource = await TryReadSkillResourceAsync(context.Agent, skillId, ct).ConfigureAwait(false);
        if (resource is { } res)
        {
            var rel = Path.GetRelativePath(context.Agent.Config!.WorkspaceRoot, res.Path).Replace('\\', '/');
            return new
            {
                success = true,
                skillId,
                name = res.Name,
                content = res.Content,
                source = "file",
                path = rel,
                mode = "direct",
            };
        }

        return ToolResult.Error(context.ToolCallId, $"Skill 不存在: {skillId}");
    }

    /// <summary>
    /// 读取 skills 目录内辅助文件并注册为 SkillModule（一次性注入，位置由 document section 决定，按读取顺序排列）。
    /// 带防路径穿越校验；仅限文本（大小上限 + 可解码校验）。返回文件绝对路径；失败返回 null。
    /// </summary>
    private static async Task<string?> TryOpenSkillResourceAsync(Agent agent, string skillId, CancellationToken ct)
    {
        var resource = await TryReadSkillResourceAsync(agent, skillId, ct).ConfigureAwait(false);
        if (resource is null)
            return null;
        var module = new SkillModule(skillId, resource.Value.Name, resource.Value.Content, agent.Role?.RoleId ?? "");
        module.Register(agent);
        agent.ContextManager!.RegisterContributor(module);
        return resource.Value.Path;
    }

    /// <summary>读取 skills 目录内辅助文件内容（不创建模块，窗口/直接返回共用）。失败返回 null。</summary>
    private static async Task<(string Path, string Name, string Content)?> TryReadSkillResourceAsync(Agent agent, string skillId, CancellationToken ct)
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
        return (filePath, name, content);
    }
}
