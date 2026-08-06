using Orange.Ams.Context;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// Grill 验收模块--验收者 Agent 持有，管理验收信号和子 agent 关联。
/// 实现 IToolVisibilityContributor（贡献验收者独有工具 AcceptAndReport/RejectWithFeedback）。
/// 实现 IContextContributor（D1 历史消息角色标记：注入父历史参考声明，紧贴 conversation section 首位）。
/// ReviewSignal 为运行时配对信号（不持久化），ChildAgentId 持久化供读档后重建关联。
/// 镜像 GrillAnswererModule 结构，差异在信号类型（ReviewResult vs bool）和工具集。
/// </summary>
[ContextContributor(90)]
public sealed class GrillReviewerModule : ModuleBase, IToolVisibilityContributor, IContextContributor
{
    /// <summary>
    /// 配对信号--子 agent 的 SubmitReport 拦截（TryInterceptReportAsync）await 此信号，验收者的 AcceptAndReport/RejectWithFeedback 解除。
    /// 运行时不持久化（读档后由 GrillBackendSystem 重建）。
    /// </summary>
    internal TaskCompletionSource<ReviewResult>? ReviewSignal;

    /// <summary>
    /// 关联子 agent ID（用于定位子的 DelegationModule 和投递反馈）。
    /// 持久化供读档后重建关联。
    /// </summary>
    internal string? ChildAgentId;

    /// <summary>
    /// 当前委托类型 ID（委托上下文标识，供归档/读档与调试定位）。
    /// </summary>
    internal string? DelegationTypeId;

    /// <summary>
    /// 拦截中的汇报类型（子 agent 通过 SubmitReport 提交，验收者审查输入）。
    /// 不归档（运行时注入，读档后子 agent 重新提交时重建）。
    /// </summary>
    internal string? PendingReportTypeId;

    /// <summary>
    /// 拦截中的汇报 JSON（子 agent 通过 SubmitReport 提交，验收者审查输入）。
    /// 不归档。
    /// </summary>
    internal string? PendingReportJson;

    // ═══════════════════════════════════════════
    //  工具可见性
    // ═══════════════════════════════════════════

    /// <summary>
    /// 贡献验收者独有工具（AcceptAndReport 通过并提交 + RejectWithFeedback 驳回反馈）。
    /// </summary>
    public IReadOnlyCollection<string> GetVisibleTools()
    {
        return new[] { "ams_AcceptAndReport", "ams_RejectWithFeedback" };
    }

    /// <summary>
    /// D1 历史消息角色标记：注入 System 声明到 conversation section 首位（priority 90 < ConversationModule 100，
    /// 保证声明在父历史消息之前）。标注父历史仅供参考，防止验收者沿用父 agent 的行为模式。
    /// 同时注入子 agent 提交的汇报（review-input section）--验收者审查输入，修复只读任务下验收者看不见汇报的问题。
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

        // 子 agent 提交的汇报（审查输入）：拦截时注入，验收者对照审查。
        // 结构化注入（review-input section），不受投递消息长度限制。
        if (!string.IsNullOrEmpty(PendingReportTypeId) && !string.IsNullOrEmpty(PendingReportJson))
        {
            var reviewBuildId = Guid.NewGuid().ToString("N");
            var reviewText = new System.Text.StringBuilder();
            reviewText.AppendLine("## 子 agent 提交的汇报（审查输入）");
            reviewText.AppendLine($"汇报类型: {PendingReportTypeId}");
            reviewText.AppendLine("汇报内容:");
            reviewText.AppendLine(PendingReportJson);
            reviewText.AppendLine();
            reviewText.AppendLine("这是子 agent 通过 SubmitReport 提交的汇报，验收通过后将被原样采纳为最终汇报。");
            reviewText.AppendLine("审查时请重点：① 对照需求文档验收标准逐项核对；② 验证汇报内容真实性（声称完成的状态是否属实）；");
            reviewText.AppendLine("③ 即使汇报声称满足需求，仍对完成产物做代码 review，找出实现本身的问题。");

            var reviewFragment = new Fragment(reviewBuildId + "#f0", reviewText.ToString());
            var reviewMessage = new Message(reviewBuildId + "#review-input", AuthorRole.User, new[] { reviewFragment });
            reviewMessage.Tags.Add("review-report-input");
            reviewMessage.Owner = this;
            operations.Add(new InjectOperation("review-input", new SingleMessageEntry(reviewBuildId + "#review-entry", reviewMessage)));
        }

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
        if (DelegationTypeId is not null)
            writer.Write("delegationTypeId", DelegationTypeId);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        ChildAgentId = reader.ReadNullableString("childAgentId");
        DelegationTypeId = reader.ReadNullableString("delegationTypeId");
    }
}
