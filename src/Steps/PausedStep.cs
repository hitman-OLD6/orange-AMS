using Orange.Ams.Handles;
using Orange.Ams.Systems;

namespace Orange.Ams.Steps;

/// <summary>
/// 暂停步骤--承载暂停期间的流程停驻（编辑安全窗口），替代当前步骤等待[暂停恢复]。
/// RunAsync 内部 await 恢复 TCS，恢复后返回 Next(原步骤Id)，执行者重新 RunAsync 原步骤（步骤幂等重入）。
/// 见 src/Systems/CONTEXT.md「暂停」「暂停恢复」。
/// </summary>
public sealed class PausedStep : Step
{
    /// <summary>恢复 TCS：<see cref="Resume"/> 完成它，唤醒 RunAsync 的 await。</summary>
    private readonly TaskCompletionSource _resumeTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>被暂停的原步骤 Id（恢复后重新 RunAsync 的目标，StepIds 常量）。</summary>
    private readonly string _originalStepId;

    /// <summary>被暂停的原步骤 Id（归档重构：PausedStep 快照写 SuspendedStepId 用）。</summary>
    internal string OriginalStepId => _originalStepId;

    /// <param name="owner">所属 Agent，不得为 null。</param>
    /// <param name="originalStepId">被暂停的原步骤 Id（StepIds 常量），不得为 null。</param>
    public PausedStep(Agent owner, string originalStepId) : base(owner)
        => _originalStepId = originalStepId ?? throw new ArgumentNullException(nameof(originalStepId));

    /// <inheritdoc />
    public override async Task<StepResult> RunAsync(CancellationToken ct)
    {
        // await 恢复 TCS；同时监听 ct（硬终止唤醒，如 Destroy/中止）
        var resumeTask = _resumeTcs.Task;
        var cancelTask = Task.Delay(Timeout.InfiniteTimeSpan, ct);
        var completed = await Task.WhenAny(resumeTask, cancelTask).ConfigureAwait(false);
        if (completed == cancelTask)
            ct.ThrowIfCancellationRequested();

        // 恢复 = 重新 RunAsync 原步骤（步骤幂等重入，Q8-a）
        return StepResult.Next(_originalStepId);
    }

    /// <inheritdoc />
    public override void Resume() => _resumeTcs.TrySetResult();

    /// <inheritdoc />
    /// <remarks>停止（阶段 4 G1）= 唤醒恢复 TCS（本身无在途，仅让执行者推进到停止处理）→ RunAsync 返回 Next(原步骤Id)，执行者 StopPending 分支拦截停驻 WaitInput。</remarks>
    public override void Stop() => _resumeTcs.TrySetResult();

    /// <inheritdoc />
    /// <remarks>挂起步骤无在途：唤醒即完成（同 Stop），不能用基类默认（等待挂起会死锁）。</remarks>
    public override Task PrestopAsync()
    {
        Stop();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task<StepResult> AbortAsync()
    {
        // 从暂停切入中止：释放 await（避免 RunAsync 卡死），转空闲步骤。
        // 中止汇报触发（S6）——经 Owner 委托后端提交中止汇报（仅子 agent 有后端）。
        _resumeTcs.TrySetResult();
        if (Owner.MainHandle is AgentHandle { BackendSystem: not null } handle)
            handle.BackendSystem!.SubmitAbortReport("用户中止");
        return Task.FromResult(StepResult.Next(StepIds.WaitInput));
    }
}
