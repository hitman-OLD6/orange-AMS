namespace Orange.Ams.Skills;

/// <summary>
/// skill 路径解析与校验辅助（SkillTools / SkillReflectionTools 共用）。
/// 防路径穿越：skill 引用仅允许指向 skills 目录内的相对路径。
/// </summary>
public static class SkillPathHelper
{
    /// <summary>解析 workspace 层 skills 根目录。</summary>
    public static string GetSkillsDir(Agent agent)
        => Path.Combine(agent.Config!.WorkspaceRoot, ".ams", "skills");

    /// <summary>
    /// 校验 skill 引用合法性（防路径穿越）：按 `/` 或 `\` 分割逐段校验，
    /// 拒绝绝对路径、`..`/`.`/空段、以及每段的非法文件名字符。允许含扩展名（辅助文件如 a/b/verify.py）。
    /// </summary>
    public static bool IsValidSkillId(string skillId)
    {
        if (string.IsNullOrWhiteSpace(skillId)) return false;
        if (Path.IsPathRooted(skillId)) return false; // 绝对路径（含 C:\、\x、/x）
        var segments = skillId.Split(new[] { '/', '\\' });
        if (segments.Any(s => s.Length == 0 || s is "." or "..")) return false;
        var invalidChars = Path.GetInvalidFileNameChars()
            .Where(c => c is not '/' and not '\\')
            .ToArray();
        if (segments.Any(s => s.IndexOfAny(invalidChars) >= 0)) return false;
        return true;
    }

    /// <summary>
    /// 按 skill 引用盘上探测 skills 目录下现有文件（不依赖注册表扫描）：
    /// 1. `{skillId}.md`（平铺 md）
    /// 2. `{skillId}/SKILL.md`（文件夹入口）
    /// 3. `{skillId}` 原样（含扩展名的辅助文件）
    /// 不存在返回 null。
    /// </summary>
    public static string? ResolveExistingSkillFile(string skillsDir, string skillId)
    {
        var candidates = new[]
        {
            Path.Combine(skillsDir, skillId + ".md"),
            Path.Combine(skillsDir, skillId, "SKILL.md"),
            Path.Combine(skillsDir, skillId),
        };
        foreach (var path in candidates)
        {
            if (File.Exists(path)) return path;
        }
        return null;
    }

    /// <summary>去掉顶部 YAML front matter，返回纯正文（无 front matter 时原样返回）。</summary>
    public static string StripFrontMatter(string content)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            content, @"^---\s*\n.*?\n---\s*\n?",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        return match.Success ? content[match.Length..] : content;
    }
}
