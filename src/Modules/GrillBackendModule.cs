using Orange.Ams.Handles;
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
/// 实现 <see cref="ITempAgentMetaStore"/>（R5/IQ-R5-2 裁定 a）——临时 agent 句柄元数据存本模块
/// （创建者侧模块，"对应 grill 模块"重解释），随创建者存档持久化；仅临时父写元数据，验收者不写。
/// </summary>
public sealed class GrillBackendModule : GrillDisabledBackendModule, ITempAgentMetaStore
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

    /// <summary>临时父句柄（R5，运行时对象，不归档）——注册在创建者管理器，正常销毁时 DisposeInternal 释放。</summary>
    internal TempAgentHandle? TempParentHandle;

    /// <summary>验收者句柄（R5，运行时对象，不归档）——注册在创建者管理器，正常销毁时 DisposeInternal 释放。</summary>
    internal TempAgentHandle? ReviewerHandle;

    /// <summary>临时 agent 句柄归档元数据（R5/IQ-R5-2/6a/7）——仅临时父写入（验收者 no-op），随模块存档持久化。重建消费式：读档重建成功后清除。</summary>
    private TempAgentArchiveMetadata? _tempAgentMeta;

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

    // ═══════════════════════════════════════════
    //  ITempAgentMetaStore 实现（R5/IQ-R5-2/6a/7）
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    public void SaveTempAgentMeta(TempAgentArchiveMetadata meta)
    {
        ArgumentNullException.ThrowIfNull(meta);
        _tempAgentMeta = meta;
    }

    /// <inheritdoc />
    public TempAgentArchiveMetadata? TryGetTempAgentMeta() => _tempAgentMeta;

    /// <inheritdoc />
    public void ClearTempAgentMeta() => _tempAgentMeta = null;

    /// <inheritdoc />
    protected internal override void OnDestroy()
    {
        // Q1-a：先取消流程（句柄 CT 链接 CTS）→ RunAsync finally 释放句柄。
        TempParentCts?.Cancel();
        ReviewerCts?.Cancel();

        // R5/IQ-R5-8：正常销毁路径释放临时 agent 句柄（不经 Archive，不写元数据）。
        // 不再同步 DisposeInternal——临时 agent 若正在执行工具，工具句柄仍是其子节点，
        // 同步销毁会触发 HandleTreeDictionary「先子后父」fail-fast。句柄实际销毁由
        // 各自流程 RunAsync 的 finally 承担。
        TempParentHandle = null;
        ReviewerHandle = null;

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
        // TempParentAgent / CurrentAnswerSignal / ReviewerAgent / CurrentReviewSignal / 句柄不归档
        // R5/IQ-R5-2/6a/7：临时 agent 句柄归档元数据随创建者存档持久化（仅临时父写入，验收者不写）
        if (_tempAgentMeta is { } meta)
            writer.Write("tempAgentCloneKind", meta.CloneKind.ToString());
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        base.ReadArchive(reader);
        // 临时父和验收者读档后为 null，下次 AskQuestion / SubmitReport 拦截时重建
        // R5：读档恢复临时 agent 句柄元数据（有则临时父主动重建；无则跳过——临时 agent 已销毁）
        var cloneKindStr = reader.ReadNullableString("tempAgentCloneKind");
        if (Enum.TryParse<TempAgentCloneKind>(cloneKindStr, out var cloneKind))
        {
            _tempAgentMeta = new TempAgentArchiveMetadata
            {
                CloneKind = cloneKind,
            };
        }
    }
}
