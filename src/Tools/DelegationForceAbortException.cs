namespace Orange.Ams.Tools;

/// <summary>
/// 委托强制终止异常--ToolGateModule 在连续强制取消达阈值后抛出。
/// RunFlowSystem 不捕获此异常（rethrow），传播到 DelegationHandlerSystem 的 catch (Exception)，
/// 返回 ToolResult.Error 终止委托。
/// </summary>
public class DelegationForceAbortException : Exception
{
    public DelegationForceAbortException(string message) : base(message) { }
}
