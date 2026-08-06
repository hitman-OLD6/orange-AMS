using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 中断模块--由桥接层注入主 agent，提供请求级 CancellationToken 软取消能力。
/// 实现 IRequestCancellationTokenContributor：RunFlowSystem 每轮 LLM 请求前读取 RequestCancellationToken，
/// Cancel() 后触发的 OperationCanceledException 经 RunFlowSystem 软取消路径（发 FlowIdleEvent，循环不退出）。
/// 中断后重建 CTS 供下次请求使用。
/// </summary>
public sealed class InterruptModule : ModuleBase, IRequestCancellationTokenContributor
{
    private CancellationTokenSource _cts = new();

    /// <summary>当前请求级 CancellationToken。RunFlowSystem 每轮读取。</summary>
    public CancellationToken RequestCancellationToken => _cts.Token;

    /// <summary>取消当前请求（软取消）。取消后重建 CTS 供下次请求使用。</summary>
    public void Cancel()
    {
        _cts.Cancel();
        _cts = new CancellationTokenSource();
    }

    protected internal override void OnDestroy()
    {
        _cts.Dispose();
        base.OnDestroy();
    }
}
