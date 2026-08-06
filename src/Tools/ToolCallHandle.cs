namespace Orange.Ams.Tools;

using Orange.Ams.Context;

/// <summary>工具调用句柄（ToolExecutionSystem 内部使用）。</summary>
public sealed class ToolCallHandle
{
    /// <summary>工具调用 ID。</summary>
    public string ToolCallId { get; }

    /// <summary>函数名（决策 88：替换 CallRecord）。</summary>
    public string FunctionName { get; }

    /// <summary>参数 JSON（决策 88：替换 CallRecord）。</summary>
    public string ArgumentsJson { get; }

    /// <summary>所属 ParseResultEntry（用于写入 ToolResultRecord）。</summary>
    public ParseResultEntry OwnerEntry { get; }

    /// <summary>超时 CTS（链接父 CT + CancelAfter(timeout)，ADR 0024）。</summary>
    public CancellationTokenSource TimeoutCts { get; }

    /// <summary>取消令牌（从 TimeoutCts.Token 取值，ADR 0024）。</summary>
    public CancellationToken CancellationToken => TimeoutCts.Token;

    /// <summary>结果 TCS。</summary>
    public TaskCompletionSource<ToolResult> Tcs { get; }

    /// <summary>归属 layer（从 LLM 参数提取，默认 null 自动分配）。</summary>
    public string? Layer { get; set; }

    /// <summary>执行阶段状态。</summary>
    public ToolCallPhase Phase { get; set; }

    /// <summary>错误缓冲区（执行阶段捕获的异常）。</summary>
    public Exception? CaughtException { get; set; }

    /// <summary>最终结果（TCS.SetResult 后填充）。</summary>
    public ToolResult? Result { get; set; }

    public ToolCallHandle(
        string toolCallId,
        string functionName,
        string argumentsJson,
        ParseResultEntry ownerEntry,
        CancellationToken cancellationToken,
        TimeSpan timeout,
        string? layer = null)
    {
        ToolCallId = toolCallId ?? throw new ArgumentNullException(nameof(toolCallId));
        FunctionName = functionName ?? throw new ArgumentNullException(nameof(functionName));
        ArgumentsJson = argumentsJson ?? throw new ArgumentNullException(nameof(argumentsJson));
        OwnerEntry = ownerEntry ?? throw new ArgumentNullException(nameof(ownerEntry));
        TimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        TimeoutCts.CancelAfter(timeout);
        Layer = layer;
        Tcs = new TaskCompletionSource<ToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Phase = ToolCallPhase.PreExec;
    }

    /// <summary>释放超时 CTS（Handle 完成或销毁时调用，ADR 0024）。</summary>
    public void DisposeTimeoutCts()
    {
        TimeoutCts.Dispose();
    }
}

/// <summary>工具调用阶段。</summary>
public enum ToolCallPhase
{
    PreExec,
    Executing,
    PostExec,
    Completed
}
