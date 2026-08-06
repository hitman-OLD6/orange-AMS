namespace Orange.Ams.Skills;

/// <summary>
/// Skill 条目来源类型。
/// </summary>
public enum SkillSource
{
    File,
    Mcp
}

/// <summary>
/// Skill 注册表条目基类。
/// </summary>
public abstract class SkillEntry
{
    public string SkillId { get; }
    public string Name { get; }
    public string Description { get; }
    public SkillSource Source { get; }

    protected SkillEntry(string skillId, string name, string description, SkillSource source)
    {
        SkillId = skillId ?? throw new ArgumentNullException(nameof(skillId));
        Name = name ?? string.Empty;
        Description = description ?? string.Empty;
        Source = source;
    }
}

/// <summary>
/// 文件型 Skill 条目。
/// </summary>
public sealed class FileSkillEntry : SkillEntry
{
    public string FilePath { get; }

    /// <summary>
    /// 缓存内容（去掉 YAML front matter 后的全文）。可空 = 尚未缓存。
    /// 由 SkillScanner 扫描时写入，供 SkillModule 静态模式复活同步读取。
    /// </summary>
    public string? Content { get; internal set; }

    public FileSkillEntry(string skillId, string name, string description, string filePath)
        : base(skillId, name, description, SkillSource.File)
    {
        FilePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
    }
}

/// <summary>
/// MCP 型 Skill 条目。
/// </summary>
public sealed class McpSkillEntry : SkillEntry
{
    public string ServerId { get; }
    public string PromptName { get; }
    internal object? McpClientRef { get; }

    public McpSkillEntry(string skillId, string name, string description, string serverId, string promptName, object? mcpClientRef = null)
        : base(skillId, name, description, SkillSource.Mcp)
    {
        ServerId = serverId ?? throw new ArgumentNullException(nameof(serverId));
        PromptName = promptName ?? throw new ArgumentNullException(nameof(promptName));
        McpClientRef = mcpClientRef;
    }
}
