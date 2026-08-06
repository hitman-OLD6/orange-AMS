namespace Orange.Ams.Tools;

/// <summary>
/// 请求级 CT 贡献者--模块实现此接口向 RunFlowSystem 贡献请求级 CancellationToken。
/// 用于取消当前 LLM 请求而不终止委托（与委托级 linkedCts 区分）。
/// ToolGateModule 实现此接口：工具没收时 Cancel 请求级 CTS，中断 pending 的 LLM 请求，
/// 使子 Agent 回到 await foreach 消费队列中的没收提示词信号。
/// </summary>
public interface IRequestCancellationTokenContributor
{
    /// <summary>获取当前请求级 CancellationToken。RunFlowSystem 每轮 LLM 请求前读取。</summary>
    CancellationToken RequestCancellationToken { get; }
}
