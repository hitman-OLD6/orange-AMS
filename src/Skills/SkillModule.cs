using System.Text;
using Orange.Ams.Context;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams.Skills;

/// <summary>
/// Skill 窗口模块——窗口化模块，注入 skill 全文到 document section。
/// 位置：priority 190（早于 FileWindow 等 document 区注入者），skill 按读取顺序排列在文档区开头（对话历史之前）。
/// 持久化：skill 原文 + 元数据（SkillId/SkillName）+ 静态模式标志。
/// 静态模式：读档时注册表无该 skill（文件已删/未扫到）时，以归档快照作为静态提示词提供者；
/// Build 时若注册表重新出现该 skill（扫描到新版本），则刷新内容并退出静态模式。
/// </summary>
[ContextContributor(190)]
public sealed class SkillModule : ModuleBase, IContextContributor, IToolVisibilityContributor
{
    public string SkillId { get; internal set; }
    public string SkillName { get; internal set; }
    public string FormattedContent { get; internal set; }

    /// <summary>
    /// 静态模式标志——true 时内容来自归档快照（注册表无该 skill），Build 时尝试复活刷新。
    /// 持久化，读档恢复后按需置位。
    /// </summary>
    public bool IsStaticSource { get; internal set; }

    public SkillModule(string skillId, string skillName, string formattedContent)
    {
        SkillId = skillId ?? throw new ArgumentNullException(nameof(skillId));
        SkillName = skillName ?? string.Empty;
        FormattedContent = formattedContent ?? throw new ArgumentNullException(nameof(formattedContent));
    }

    internal SkillModule()
    {
        SkillId = "";
        SkillName = "";
        FormattedContent = "";
    }

    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        // 静态模式复活：注册表重新出现该 skill（扫描到新版本）→ 用缓存内容刷新并退出静态模式
        if (IsStaticSource)
        {
            if (SkillRegistry.Get(SkillId) is FileSkillEntry fileEntry && fileEntry.Content is { Length: > 0 } latest)
            {
                FormattedContent = latest;
                SkillName = fileEntry.Name;
                IsStaticSource = false;
            }
        }

        // 反思模式：XML 风格包装 + ====== 隔断（与提示词片段/反思对象/委托块隔离，防多工作流冲突）
        var buildId = Guid.NewGuid().ToString();
        var content = Owner?.Config?.ReflectionMode == true
            ? ReflectionWrapping.Wrap("skill", new Dictionary<string, string>
            {
                ["id"] = SkillId,
                ["name"] = SkillName,
            }, FormattedContent)
            : $"## Skill: {SkillName}\nSkill ID: {SkillId}\n---\n{FormattedContent}";
        var sb = new StringBuilder();
        sb.AppendLine(content);
        var fragment = new Fragment(buildId + "#f0", sb.ToString());
        var message = new Message(buildId + "#skill", AuthorRole.User, new[] { fragment });
        message.Tags.Add("skill-window");
        message.Owner = this;
        var entry = new SingleMessageEntry(buildId + "#skill-entry", message);
        operations.Add(new InjectOperation("document", entry));
        return operations;
    }

    public IReadOnlyCollection<string> GetVisibleTools()
    {
        return new[] { "ams_CloseSkill" };
    }

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        writer.Write("skillId", SkillId);
        writer.Write("skillName", SkillName);
        writer.Write("formattedContent", FormattedContent);
        writer.Write("isStaticSource", IsStaticSource);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        SkillId = reader.ReadString("skillId");
        SkillName = reader.ReadString("skillName");
        FormattedContent = reader.ReadString("formattedContent");
        IsStaticSource = reader.ReadBool("isStaticSource");
    }
}
