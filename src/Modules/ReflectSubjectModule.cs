using Orange.Ams.Assets;
using Orange.Ams.Context;

namespace Orange.Ams;

/// <summary>
/// 反思对象模块——反思 agent 专属普通模块（外挂注入，不污染 RoleModule）。
/// 持原任务 Role 的系统提示词（最新版，经 PromptFragmentManager 拉取）+ 片段元数据，
/// IContextContributor 注入 system section，包装格式与其他模块反思模式一致
/// （&lt;prompt-fragment id/version/path/editable&gt;），并标注"反思对象（本次优化目标）"。
/// 由 ReflectionAgentFactory 创建并注册。
/// </summary>
[ContextContributor(150)]
public sealed class ReflectSubjectModule : ModuleBase, IContextContributor
{
    /// <summary>原任务 RoleId（读档时 RoleModule 恢复的角色）。</summary>
    public string OriginalRoleId { get; private set; }

    /// <summary>原 Role 提示词片段 ID（无片段引用时等于 RoleId）。</summary>
    public string FragmentId { get; private set; }

    /// <summary>片段最新版内容（从管理器拉取，非归档快照）。</summary>
    public string Content { get; private set; }

    /// <summary>片段元数据（版本/路径/可编辑性，供注入标注）。</summary>
    public PromptFragmentInfo? Info { get; private set; }

    /// <summary>创建反思对象模块（由 ReflectionAgentFactory 调用）。</summary>
    public ReflectSubjectModule(string originalRoleId, string fragmentId, string content, PromptFragmentInfo? info)
    {
        OriginalRoleId = originalRoleId ?? throw new ArgumentNullException(nameof(originalRoleId));
        FragmentId = fragmentId ?? throw new ArgumentNullException(nameof(fragmentId));
        Content = content ?? throw new ArgumentNullException(nameof(content));
        Info = info;
    }

    /// <summary>读档用无参构造（反射创建空壳）。</summary>
    internal ReflectSubjectModule()
    {
        OriginalRoleId = "";
        FragmentId = "";
        Content = "";
        Info = null;
    }

    /// <summary>
    /// 构建上下文：注入反思对象到 role-prompt section（中间区）。
    /// grill-context-section-ordering（I6b）：反思对象 = 原 role 提示词全文，语义与角色提示词同类，
    /// 改 User role 后注入 role-prompt section（系统提示词唯一来源为指令模块基础指令）。
    /// 包装格式与 RoleModule 反思注入一致（&lt;prompt-fragment id/version/path/editable&gt;），
    /// 附加"反思对象"标注使反思者明确本次优化目标。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        var version = Info?.Version ?? "?";
        var filePath = Info?.FilePath ?? "";
        var editable = (Info?.Editable ?? false).ToString().ToLowerInvariant();

        // R3：反思模式包装统一 ====== 隔断 + XML 风格（ReflectionWrapping）——反思对象独立成块，防与其他工作流程冲突
        var text = ReflectionWrapping.Wrap("reflect-subject", new Dictionary<string, string>
        {
            ["original-role"] = OriginalRoleId,
            ["fragment"] = FragmentId,
            ["version"] = version,
            ["path"] = filePath,
            ["editable"] = editable,
        }, $"## 反思对象（本次优化目标）\n" +
           $"这是原任务 Role（{OriginalRoleId}）的系统提示词**最新版**。审视它并基于任务执行情况优化它。\n" +
           $"{Content}");

        var fragment = new Fragment(Guid.NewGuid().ToString(), text);
        var message = new Message(Guid.NewGuid().ToString(), AuthorRole.User, new[] { fragment });
        var entry = new SingleMessageEntry(Guid.NewGuid().ToString(), message);
        operations.Add(new InjectOperation("role-prompt", entry));
        return operations;
    }
}
