using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using Orange.Ams.Skills;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// skill 反思工具集——反思者生成/健全化 skill 的专用工具（引擎机制必需，无条件注册，可见性由 ReflectorRole 白名单控制）。
/// 自带写 `.ams/skills` 目录能力（专用放行，非放宽 BasicTools 受保护目录拦截）：
/// - CreateSkill：检查重名（已存在则拒绝并引导优化路径）→ 写入 .ams/skills/{skillId}/SKILL.md（文件夹形态，YAML front matter name/description + 正文）
///   → 打开 skill 编辑窗口（SkillEditModule）注入全文。skillId 允许含路径段（如 a/b），带防路径穿越校验。
/// - ReplaceInSkill / WriteSkill：按 skillId 盘上探测（平铺 {skillId}.md 或文件夹 {skillId}/SKILL.md）编辑
///   （补丁替换 / 整体重写正文保留 front matter），直写盘即时生效，窗口自动同步。
/// - CloseSkillEdit：移除 skill 编辑窗口。
/// </summary>
[ToolPackage("skill")]
public static class SkillReflectionTools
{
    // ═══════════════════════════════════════════
    //  skill 编辑工具（skillId 直连，直写盘）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 创建新 skill：检查重名（已存在则拒绝，提示走优化路径）→ 写入 `.ams/skills/{skillId}.md`
    /// （YAML front matter: name/description + 正文）→ 打开 skill 编辑窗口注入全文。
    /// </summary>
    [ToolFunction("创建新 skill：写入 .ams/skills/{skillId}/SKILL.md（YAML front matter name/description + 正文），并打开 skill 编辑窗口注入全文。若同名 skill 已存在则拒绝创建（应改用 ReplaceInSkill/WriteSkill 优化已有 skill）。")]
    public static ToolResult CreateSkill(
        [ToolParameter("skill 标识（文件夹名，可含路径段如 a/b）")] string skillId,
        [ToolParameter("skill 名称（front matter name）")] string name,
        [ToolParameter("skill 描述（front matter description，说明适用场景/触发条件）")] string description,
        [ToolParameter("skill 正文内容（工作流程，建议按 适用场景 → 工作流程步骤 → 注意事项/常见坑 三段组织，内容须源自任务真实执行）")] string content,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(skillId))
            return ToolResult.Error(context.ToolCallId, "缺少参数: skillId");
        if (string.IsNullOrWhiteSpace(content))
            return ToolResult.Error(context.ToolCallId, "缺少参数: content");
        if (!SkillPathHelper.IsValidSkillId(skillId))
            return ToolResult.Error(context.ToolCallId, $"非法的 skillId: '{skillId}'（不允许 ..、绝对路径、空段或非法字符）。");

        try
        {
            var skillsDir = SkillPathHelper.GetSkillsDir(context.Agent);
            var skillPath = Path.Combine(skillsDir, skillId, "SKILL.md");

            // 重名检查：注册表已存在 或 平铺/文件夹任一形态文件已存在 → 拒绝创建，引导优化路径
            if (SkillRegistry.Get(skillId) is not null
                || SkillPathHelper.ResolveExistingSkillFile(skillsDir, skillId) is not null)
            {
                return ToolResult.Error(context.ToolCallId,
                    $"skill '{skillId}' 已存在，不允许覆盖创建。请使用 ReplaceInSkill / WriteSkill（按 skillId）优化已有 skill。");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(skillPath)!);
            var fileContent = BuildSkillFile(name, description, content);
            AtomicWrite(skillPath, fileContent);

            // 打开 skill 编辑窗口：注入全文
            var module = new SkillEditModule(skillId, content, context.Agent.Role?.RoleId ?? "");
            module.Register(context.Agent);
            context.Agent.ContextManager!.RegisterContributor(module);

            var result = new
            {
                success = true,
                skillId,
                path = skillPath,
                bytes = Encoding.UTF8.GetByteCount(fileContent),
                message = $"skill '{skillId}' 已创建并写入 {skillPath}，编辑窗口已打开。可用 ReplaceInSkill / WriteSkill 继续修改，CloseSkillEdit 关闭窗口。",
            };
            return ToolResult.Success(context.ToolCallId, JsonSerializer.Serialize(result));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"创建 skill 失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 补丁替换 skill 文件正文中的文本（oldText 必须唯一匹配）。按 skillId 直写盘，即时生效，编辑窗口自动同步。
    /// 双变体匹配（原样 + 归一化到文件行尾风格），对齐 ToolHelpers.ReplaceInFile。
    /// </summary>
    [ToolFunction("补丁替换 skill 文件内容（oldText 必须唯一匹配）。按 skillId 定位平铺 .md 或文件夹 SKILL.md 直写盘，编辑窗口自动同步。")]
    public static ToolResult ReplaceInSkill(
        [ToolParameter("skill 标识")] string skillId,
        [ToolParameter("被替换的旧文本（必须唯一匹配）")] string oldText,
        [ToolParameter("替换后的新文本")] string newText,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(skillId))
            return ToolResult.Error(context.ToolCallId, "缺少参数: skillId");
        if (string.IsNullOrWhiteSpace(oldText))
            return ToolResult.Error(context.ToolCallId, "缺少参数: oldText");
        if (!SkillPathHelper.IsValidSkillId(skillId))
            return ToolResult.Error(context.ToolCallId, $"非法的 skillId: '{skillId}'（不允许 ..、绝对路径、空段或非法字符）。");

        try
        {
            var skillPath = SkillPathHelper.ResolveExistingSkillFile(SkillPathHelper.GetSkillsDir(context.Agent), skillId);
            if (skillPath is null)
                return ToolResult.Error(context.ToolCallId, $"skill 文件不存在: {skillId}（请先 CreateSkill）");

            var current = File.ReadAllText(skillPath);
            var fileLineEnding = ToolHelpers.DetectLineEnding(current);

            // 双变体匹配：原样 + 归一化到文件行尾风格（对齐 ToolHelpers.ReplaceInFile）
            var normalizedOldText = ToolHelpers.NormalizeLineEndings(oldText, fileLineEnding);
            var countOriginal = CountOccurrences(current, oldText);
            var countNormalized = oldText != normalizedOldText
                ? CountOccurrences(current, normalizedOldText)
                : 0;

            // 优先用原样变体（行尾已与文件一致），否则用归一化变体
            var (matchedOldText, matchedCount) = countOriginal > 0
                ? (oldText, countOriginal)
                : (normalizedOldText, countNormalized);

            if (matchedCount == 0)
                return ToolResult.Error(context.ToolCallId, "oldText 在 skill 文件中不存在，请检查文本");
            if (matchedCount > 1)
                return ToolResult.Error(context.ToolCallId, $"oldText 在 skill 文件中出现 {matchedCount} 次，不唯一。请提供更多上下文使匹配唯一");

            var normalizedNewText = ToolHelpers.NormalizeLineEndings(newText, fileLineEnding);
            var updated = current.Replace(matchedOldText, normalizedNewText);
            AtomicWrite(skillPath, updated);

            // 窗口同步（SkillEditModule 存在时更新为替换后全文）
            SyncEditWindow(context.Agent, skillId, updated);

            return ToolResult.Success(context.ToolCallId,
                JsonSerializer.Serialize(new { replaced = true, skillId }));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"替换失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 整体重写 skill 文件正文（保留 front matter）。按 skillId 直写盘，即时生效，编辑窗口自动同步。
    /// </summary>
    [ToolFunction("整体重写 skill 文件正文（保留 YAML front matter name/description）。按 skillId 定位平铺 .md 或文件夹 SKILL.md 直写盘，编辑窗口自动同步。")]
    public static ToolResult WriteSkill(
        [ToolParameter("skill 标识")] string skillId,
        [ToolParameter("新的正文内容")] string content,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(skillId))
            return ToolResult.Error(context.ToolCallId, "缺少参数: skillId");
        if (string.IsNullOrWhiteSpace(content))
            return ToolResult.Error(context.ToolCallId, "缺少参数: content");
        if (!SkillPathHelper.IsValidSkillId(skillId))
            return ToolResult.Error(context.ToolCallId, $"非法的 skillId: '{skillId}'（不允许 ..、绝对路径、空段或非法字符）。");

        try
        {
            var skillPath = SkillPathHelper.ResolveExistingSkillFile(SkillPathHelper.GetSkillsDir(context.Agent), skillId);
            if (skillPath is null)
                return ToolResult.Error(context.ToolCallId, $"skill 文件不存在: {skillId}（请先 CreateSkill）");

            var full = File.ReadAllText(skillPath);
            var match = Regex.Match(full, @"^---\s*\n.*?\n---\s*\n?", RegexOptions.Singleline);
            var newFull = match.Success ? full[..match.Length] + content : content;
            AtomicWrite(skillPath, newFull);

            // 窗口同步（SkillEditModule 存在时更新为写入后全文）
            SyncEditWindow(context.Agent, skillId, newFull);

            return ToolResult.Success(context.ToolCallId,
                JsonSerializer.Serialize(new { rewritten = true, skillId }));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"重写失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 关闭 skill 编辑窗口，从上下文移除 skill 内容（编辑工具不再可见）。
    /// </summary>
    [ToolFunction("关闭 skill 编辑窗口，从上下文移除 skill 内容（ReplaceInSkill/WriteSkill 不再可见）。文件本身保留。")]
    public static ToolResult CloseSkillEdit(
        [ToolParameter("skill 标识")] string skillId,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(skillId))
            return ToolResult.Error(context.ToolCallId, "缺少参数: skillId");

        try
        {
            var module = context.Agent.GetModules<SkillEditModule>()
                .FirstOrDefault(m => m.SkillId == skillId);
            if (module is null)
                return ToolResult.Error(context.ToolCallId, $"skill 编辑窗口不存在: {skillId}");

            context.Agent.ContextManager!.UnregisterContributor(module);
            context.Agent.RemoveModule(module);

            return ToolResult.Success(context.ToolCallId,
                JsonSerializer.Serialize(new { closed = true, skillId }));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"关闭 skill 编辑窗口失败: {ex.Message}");
        }
    }

    // ═══════════════════════════════════════════
    //  内部辅助
    // ═══════════════════════════════════════════

    /// <summary>组装 skill 文件内容（YAML front matter + 正文）。</summary>
    private static string BuildSkillFile(string name, string description, string content)
        => $"---\nname: {name}\ndescription: {description}\n---\n\n{content}";

    /// <summary>
    /// 原子写入（临时文件 + File.Move），UTF8 无 BOM。
    /// 覆盖已有非空文件时自适应原始行尾风格（对齐 ToolHelpers.WriteFile），避免破坏原文件行尾。
    /// </summary>
    private static void AtomicWrite(string path, string content)
    {
        // 覆盖已有非空文件时，自适应原始行尾风格
        if (File.Exists(path) && new FileInfo(path).Length > 0)
        {
            var fileLineEnding = ToolHelpers.DetectLineEndingFromFile(path);
            content = ToolHelpers.NormalizeLineEndings(content, fileLineEnding);
        }

        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, path, overwrite: true);
    }

    /// <summary>窗口同步：SkillEditModule 存在时更新内容为写入后全文。</summary>
    private static void SyncEditWindow(Agent agent, string skillId, string fullContent)
    {
        var module = agent.GetModules<SkillEditModule>().FirstOrDefault(m => m.SkillId == skillId);
        if (module is not null)
            module.UpdateContent(fullContent);
    }

    /// <summary>统计 needle 在 haystack 中出现的次数。</summary>
    private static int CountOccurrences(string haystack, string needle)
    {
        if (string.IsNullOrEmpty(needle))
            return 0;
        var count = 0;
        var index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }
}
