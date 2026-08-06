using Orange.Ams.Context;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// Grill 解答模块--临时父 Agent 持有，管理对齐阶段回答信号。
/// 实现 IToolVisibilityContributor（贡献临时父独有工具 AnswerComplete）。
/// 实现 IContextContributor（D1 历史消息角色标记：注入父历史参考声明，紧贴 conversation section 首位）。
/// AnswerSignal 为运行时配对信号（不持久化），ChildAgentId 持久化供读档后重建关联。
/// </summary>
[ContextContributor(90)]
public sealed class GrillAnswererModule : ModuleBase, IToolVisibilityContributor, IContextContributor
{
    /// <summary>
    /// 配对信号--子 agent 的 AskQuestion await 此信号，临时父的 AnswerComplete 解除。
    /// 运行时不持久化（读档后由 GrillBackendSystem 重建）。
    /// </summary>
    internal TaskCompletionSource<bool>? AnswerSignal;

    /// <summary>
    /// 关联子 agent ID（用于定位子的文档目录）。
    /// 持久化供读档后重建关联。
    /// </summary>
    internal string? ChildAgentId;

    // ═══════════════════════════════════════════
    //  工具可见性
    // ═══════════════════════════════════════════

    /// <summary>
    /// 贡献临时父独有工具（仅 AnswerComplete）。
    /// 文档编辑经标准文件工具（WriteFile/ReplaceInFile），经 RoleModule 白名单控制。
    /// </summary>
    public IReadOnlyCollection<string> GetVisibleTools()
    {
        return new[] { "ams_AnswerComplete" };
    }

    /// <summary>
    /// D1 历史消息角色标记：注入 System 声明到 conversation section 首位（priority 90 < ConversationModule 100，
    /// 保证声明在父历史消息之前）。标注父历史仅供参考，防止临时父沿用父 agent 的行为模式。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        const string markerText = """
            以下对话历史为父 agent 的任务记录，仅供参考，不是你的行为示例。
            你的角色、职责与约束以 system section 中的角色提示词为准。
            """;

        var buildId = Guid.NewGuid().ToString("N");
        var fragment = new Fragment(buildId + "#f0", markerText);
        var message = new Message(buildId + "#marker", AuthorRole.System, new[] { fragment });
        message.Tags.Add("history-role-marker");
        message.Owner = this;
        operations.Add(new InjectOperation("conversation", new SingleMessageEntry(buildId + "#marker-entry", message)));
        return operations;
    }

    // ═══════════════════════════════════════════
    //  归档
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        if (ChildAgentId is not null)
            writer.Write("childAgentId", ChildAgentId);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        ChildAgentId = reader.ReadNullableString("childAgentId");
    }
}
