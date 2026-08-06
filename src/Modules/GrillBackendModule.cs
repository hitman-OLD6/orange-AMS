using Orange.Ams.Serialization;
using Orange.Ams.Systems;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// Grill 后端模块--GrillDisabledBackendModule 子类，grill 模式委托后端，持临时父 Agent 引用和配对信号。
/// 继承 GrillDisabledBackendModule（CanUseGrill=false），防止 grill 嵌套死锁。
/// 临时父引用不归档（读档后 Phase=Alignment 时下次 AskQuestion 重建）。
/// 配对信号为运行时对象不归档。
/// 验收者引用不归档（读档后 Phase=Implementation 时下次 SubmitReport 拦截重建）。
/// </summary>
public sealed class GrillBackendModule : GrillDisabledBackendModule
{
    /// <summary>临时父 Agent 引用（不归档--读档后 Phase=Alignment 时下次 AskQuestion 重建）。V2 裁定 a：单临时父跨多轮。</summary>
    internal Agent? TempParentAgent;

    /// <summary>临时父的 CancellationTokenSource（C6 修复：替代 CancellationToken.None，可正确取消）。</summary>
    internal CancellationTokenSource? TempParentCts;

    /// <summary>当前轮配对信号（不归档）。子 agent AskQuestion await 此信号，临时父 AnswerComplete 解除。</summary>
    internal TaskCompletionSource<bool>? CurrentAnswerSignal;

    /// <summary>
    /// 拦截中的汇报（子 agent 通过 SubmitReport 提交、待验收者确认）。不归档。
    /// 验收通过（AcceptAndReport）时按此原样提交；驳回后子 agent 重新提交覆盖。
    /// </summary>
    internal string? PendingReportTypeId;

    /// <summary>拦截中的汇报 JSON（子 agent 提交、待验收者确认）。不归档。</summary>
    internal string? PendingReportJson;

    /// <summary>验收者 Agent 引用（不归档--读档后 Phase=Implementation 时下次拦截汇报重建）。每轮独立克隆，不复用。</summary>
    internal Agent? ReviewerAgent;

    /// <summary>验收者的 CancellationTokenSource（可正确取消）。</summary>
    internal CancellationTokenSource? ReviewerCts;

    /// <summary>当前轮验收信号（不归档）。子 agent SubmitReport 拦截 await 此信号，验收者 AcceptAndReport/RejectWithFeedback 解除。</summary>
    internal TaskCompletionSource<ReviewResult>? CurrentReviewSignal;

    /// <summary>运行时构造。</summary>
    public GrillBackendModule(string delegationId, string delegationTypeId)
        : base(delegationId, delegationTypeId)
    {
    }

    /// <summary>读档用无参构造。</summary>
    internal GrillBackendModule() { }

    /// <inheritdoc />
    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        yield return new GrillBackendSystem(this, owner);
    }

    /// <inheritdoc />
    protected internal override void OnDestroy()
    {
        // C6 修复：取消临时父 CTS
        TempParentCts?.Cancel();
        TempParentCts?.Dispose();
        TempParentCts = null;

        // 销毁临时父（若存在）
        if (TempParentAgent is { } temp && !temp.IsDestroyed)
        {
            temp.Destroy();
        }
        TempParentAgent = null;

        // 取消未完成对齐信号
        CurrentAnswerSignal?.TrySetCanceled();
        CurrentAnswerSignal = null;

        // 销毁验收者（若存在）
        ReviewerCts?.Cancel();
        ReviewerCts?.Dispose();
        ReviewerCts = null;

        if (ReviewerAgent is { } reviewer && !reviewer.IsDestroyed)
        {
            reviewer.Destroy();
        }
        ReviewerAgent = null;

        // 取消未完成验收信号
        CurrentReviewSignal?.TrySetCanceled();
        CurrentReviewSignal = null;

        base.OnDestroy();
    }

    // ═══════════════════════════════════════════
    //  归档（临时父/验收者引用和信号不归档）
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        base.WriteArchive(writer);
        // TempParentAgent / CurrentAnswerSignal / ReviewerAgent / CurrentReviewSignal 不归档
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        base.ReadArchive(reader);
        // 临时父和验收者读档后为 null，下次 AskQuestion / SubmitReport 拦截时重建
    }
}
