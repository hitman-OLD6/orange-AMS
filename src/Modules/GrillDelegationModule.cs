using Orange.Ams.Context;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;
using System.Text;

namespace Orange.Ams;

/// <summary>
/// Grill 委托状态模块--grill 模式专用，持委托对齐/实现两阶段状态。
/// 实现 IToolVisibilityContributor（贡献子 agent 独有工具 AskQuestion/SwitchToImplementation）。
/// 实现 IContextContributor（Implementation 阶段注入验收指令：完成后直接 SubmitReport 自动触发验收）。
/// ModuleBase 已实现 IArchiveSerializable，无需重复声明。
/// </summary>
[ContextContributor(125)]
public sealed class GrillDelegationModule : ModuleBase, IToolVisibilityContributor, IContextContributor
{
    /// <summary>Grill 轮次门控：最大提问轮次。超过后自动切换到实现阶段。</summary>
    public const int MaxGrillRounds = 20;

    /// <summary>验收轮次门控：最大验收轮次。超过后强制提交 Failure 汇报。</summary>
    public const int MaxReviewRounds = 5;

    /// <summary>实现阶段 RoleId（来自委托定义 DelegationDefinition.BoundRoleId）。</summary>
    public string BoundRoleId { get; private set; } = string.Empty;

    /// <summary>当前阶段（默认对齐）。</summary>
    public GrillPhase Phase { get; internal set; } = GrillPhase.Alignment;

    /// <summary>当前 grill 提问轮次计数（每次 AskQuestion 递增）。</summary>
    internal int GrillRoundCount { get; set; }

    /// <summary>当前验收轮次计数（每次 SubmitReport 汇报拦截递增）。</summary>
    internal int ReviewRoundCount { get; set; }

    /// <summary>运行时构造。</summary>
    public GrillDelegationModule(string boundRoleId)
    {
        BoundRoleId = boundRoleId ?? throw new ArgumentNullException(nameof(boundRoleId));
    }

    /// <summary>读档用无参构造。</summary>
    internal GrillDelegationModule() { }

    // ═══════════════════════════════════════════
    //  工具可见性
    // ═══════════════════════════════════════════

    /// <summary>
    /// 贡献子 agent 独有工具（白名单）。
    /// Alignment 阶段：AskQuestion 提问 + SwitchToImplementation 客观守门。
    /// Implementation 阶段：无额外工具--验收由 SubmitReport 拦截自动触发
    /// （SubmitReport 为通用工具，经业务 Role 白名单可见，对齐阶段 GrillAlignerRole 不含 SubmitReport 天然不可见）。
    /// </summary>
    public IReadOnlyCollection<string> GetVisibleTools()
    {
        if (Phase == GrillPhase.Alignment)
            return new[] { "ams_AskQuestion", "ams_SwitchToImplementation" };
        return Array.Empty<string>();
    }

    // ═══════════════════════════════════════════
    //  上下文贡献
    // ═══════════════════════════════════════════

    /// <summary>
    /// Implementation 阶段注入 grill 验收约束指令。
    /// 告知子 agent：完成后直接 SubmitReport 提交汇报，系统自动触发验收；失败类直接提交不验收。
    /// Alignment 阶段不注入（对齐阶段的指令由 GrillAlignerRole PromptText 承担）。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        if (Phase != GrillPhase.Implementation)
            return operations;

        var sb = new StringBuilder();
        sb.AppendLine("## Grill 验收约束");
        sb.AppendLine("你处于 grill 模式的实现阶段。完成后**直接**提交汇报，系统会自动触发验收：");
        sb.AppendLine("- **成功完成**：调用 `SubmitReport` 提交成功类汇报。提交后系统自动创建验收者审查你的汇报和完成产物。");
        sb.AppendLine("  验收通过则你的汇报被原样采纳；验收驳回则按反馈修改汇报或产物后重新调用 `SubmitReport`。");
        sb.AppendLine("- **无法完成**（失败/能力不足/不可行）：调用 `SubmitReport` 提交 Failure/CapabilityGap/Impossible 失败汇报（直接提交，不经验收）。");
        sb.AppendLine($"- 验收最多 {MaxReviewRounds} 轮。验收驳回后根据反馈修改并重新调用 `SubmitReport`。");

        var buildId = Guid.NewGuid().ToString("N");
        var fragment = new Fragment(buildId + "#f0", sb.ToString());
        var message = new Message(buildId + "#grill-impl", AuthorRole.System, new[] { fragment });
        message.Tags.Add("grill-impl-constraint");
        message.Owner = this;
        operations.Add(new InjectOperation("instruction", new SingleMessageEntry(buildId + "#grill-impl-entry", message)));
        return operations;
    }

    // ═══════════════════════════════════════════
    //  归档
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        writer.Write("boundRoleId", BoundRoleId);
        writer.Write("phase", Phase.ToString());
        writer.Write("grillRoundCount", GrillRoundCount);
        writer.Write("reviewRoundCount", ReviewRoundCount);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        BoundRoleId = reader.ReadString("boundRoleId");
        Phase = Enum.TryParse<GrillPhase>(reader.ReadString("phase"), out var p) ? p : GrillPhase.Alignment;
        GrillRoundCount = reader.ReadInt("grillRoundCount");
        ReviewRoundCount = reader.ReadInt("reviewRoundCount");
    }
}

/// <summary>Grill 委托阶段。</summary>
public enum GrillPhase
{
    /// <summary>对齐阶段--子 agent 初始 Role=GrillAlignerRole。</summary>
    Alignment,

    /// <summary>实现阶段--客观守门通过后切 BoundRoleId。验收阶段在此阶段内进行。</summary>
    Implementation,
}

/// <summary>
/// 验收结果--验收者审查后通过或驳回的信号载荷。
/// Accepted=true 时验收者已代提交汇报并 Cancel LinkedCts，子 agent 被终止。
/// Accepted=false 时 Feedback 携带驳回原因+修改建议，作为 ToolResult 返回给子 agent。
/// </summary>
public sealed record ReviewResult(bool Accepted, string? Feedback)
{
    public static ReviewResult AcceptedResult => new(true, null);
    public static ReviewResult Rejected(string feedback) => new(false, feedback);
}
