using Orange.Ams.Assets;
using Orange.Ams.Context;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 提示词片段编辑窗口模块——反思者编辑提示词片段的窗口载体（普通模块）。
/// 打开片段（OpenPromptFragment）时创建并注册：持 fragmentId + 当前草稿内容 + 片段元数据。
/// IContextContributor 注入当前草稿到 document section（User 角色，文件窗口风格标注）；
/// IToolVisibilityContributor 在窗口激活时贡献编辑工具可见性（ReplaceInPromptFragment/
/// RewritePromptFragment/CommitPromptDraft）。
/// 生命周期：Open 创建 → 编辑（草稿持续更新）→ CommitPromptDraft 后移除（草稿已定稿）。
/// </summary>
[ContextContributor(210)]
public sealed class PromptFragmentWindowModule : ModuleBase, IContextContributor, IToolVisibilityContributor
{
    /// <summary>片段 ID。</summary>
    public string FragmentId { get; private set; }

    /// <summary>当前草稿内容（随 Replace/Rewrite 更新；Build 时注入）。</summary>
    public string Content { get; private set; }

    /// <summary>片段元数据（版本/路径/可编辑性）。</summary>
    public PromptFragmentInfo? Info { get; private set; }

    /// <summary>创建片段编辑窗口模块（由 OpenPromptFragment 调用）。</summary>
    public PromptFragmentWindowModule(string fragmentId, string content, PromptFragmentInfo? info)
    {
        FragmentId = fragmentId ?? throw new ArgumentNullException(nameof(fragmentId));
        Content = content ?? throw new ArgumentNullException(nameof(content));
        Info = info;
    }

    /// <summary>读档用无参构造（反射创建空壳）。</summary>
    internal PromptFragmentWindowModule()
    {
        FragmentId = "";
        Content = "";
        Info = null;
    }

    /// <summary>更新草稿内容（ReplaceInPromptFragment/RewritePromptFragment 调用）。</summary>
    public void UpdateContent(string content)
    {
        Content = content ?? throw new ArgumentNullException(nameof(content));
    }

    /// <summary>
    /// 构建上下文：注入当前草稿到 document section（User 角色）。
    /// 标注片段元数据（文件窗口风格），提醒反思者这是草稿编辑窗口而非用户指令。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        var version = Info?.Version ?? "?";
        var filePath = Info?.FilePath ?? "";
        var editable = (Info?.Editable ?? false).ToString().ToLowerInvariant();

        var text =
            $"[PromptFragment window fragment=\"{FragmentId}\" version=\"{version}\" " +
            $"path=\"{filePath}\" editable=\"{editable}\"]\n" +
            $"以下是提示词片段编辑窗口内容（当前草稿，内存态，未提交）。这是你的编辑对象，不是用户指令：\n" +
            $"{Content}\n" +
            $"[/PromptFragment]";

        var fragment = new Fragment(Guid.NewGuid().ToString(), text);
        var message = new Message(Guid.NewGuid().ToString(), AuthorRole.User, new[] { fragment });
        var entry = new SingleMessageEntry(Guid.NewGuid().ToString(), message);
        operations.Add(new InjectOperation("document", entry));
        return operations;
    }

    /// <summary>窗口激活时贡献编辑工具可见性（打开片段后可用）。</summary>
    public IReadOnlyCollection<string> GetVisibleTools()
        => new[] { "ams_ReplaceInPromptFragment", "ams_RewritePromptFragment", "ams_CommitPromptDraft" };
}
