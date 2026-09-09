namespace Orange.Ams.Steps;

using Orange.Ams.Serialization;
using Orange.Ams.Tools;

/// <summary>
/// 请求步骤（需求 R13 步骤 3，QI8a/QI9a）——组装请求级 CT + 发送请求。
/// StreamStartedEvent 由 ApiRequestSystem 内部投递（QI8a），本步骤不投。
/// </summary>
public sealed class RequestStep : Step
{
    public RequestStep(Agent owner) : base(owner) { }

    /// <summary>在途请求 CTS（Pause 幂等取消用；RunAsync 结束清空）。</summary>
    private CancellationTokenSource? _requestCts;

    public override async Task<StepResult> RunAsync(CancellationToken ct)
    {
        var aiRequest = Owner.AgentFlow!.CurrentAiRequest!;
        var ctx = Owner.AgentFlow!.CurrentAiRequestContext!;
        _requestCts = BuildLinkedCts(ct); // 原 RunFlowSystem.BuildLinkedCts 迁入
        using var linkedCts = _requestCts;
        try
        {
            var aiResponse = await Owner.AiService!.RequestSystem!.ExecuteAsync(ctx, aiRequest, linkedCts.Token)
                .ConfigureAwait(false);

            Owner.AgentFlow!.CurrentAiResponse = aiResponse; // 共享状态槽
        }
        finally
        {
            _requestCts = null;
        }
        return StepResult.Next(StepIds.Parse);
    }

    /// <inheritdoc />
    /// <remarks>暂停 = 幂等取消在途请求（结果不写对话历史）+ 移入挂起区（门户记录），恢复重发。</remarks>
    public override void Pause() => _requestCts?.Cancel();

    /// <inheritdoc />
    /// <remarks>
    /// 停止 = 取消在途请求（结果不写对话历史，OCE 传播给执行者 StopPending 分支）。
    /// PrestopAsync 用基类默认：等请求自然完成后停驻（无损失），RunAsync finally 已清空 <see cref="_requestCts"/>，
    /// 故此处的取消在 prestop 路径下为 no-op。
    /// </remarks>
    public override void Stop() => _requestCts?.Cancel();

    /// <inheritdoc />
    /// <remarks>归档 = 写在途状态（请求轮中断恢复由 StepId 映射到 BuildContext 重走）。</remarks>
    public override void Archive(ArchiveWriter writer)
        => writer.Write("requestPending", _requestCts is not null);

    /// <summary>
    /// 组装请求级链接 CTS：合并所有 IRequestCancellationTokenContributor 的 CT（原 RunFlowSystem 迁入）。
    /// 每轮读取最新值；释放旧 CTS 避免资源泄漏。无 contributor 时按 DefaultRequestTimeout 超时。
    /// </summary>
    private CancellationTokenSource BuildLinkedCts(CancellationToken ct)
    {
        var requestCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        CancellationTokenSource? previousCts = null;
        foreach (var contributor in Owner.AllModules.OfType<IRequestCancellationTokenContributor>())
        {
            if (contributor.RequestCancellationToken.CanBeCanceled)
            {
                previousCts = requestCts;
                requestCts = CancellationTokenSource.CreateLinkedTokenSource(
                    requestCts.Token, contributor.RequestCancellationToken);
                previousCts.Dispose();
            }
        }
        // R17 阶段4补充：无条件兜底超时——contributor 是额外提前取消源，非替代兜底超时
        requestCts.CancelAfter(Owner.Config!.DefaultRequestTimeout);
        return requestCts;
    }
}
