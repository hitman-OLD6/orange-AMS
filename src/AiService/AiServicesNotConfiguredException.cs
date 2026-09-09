namespace Orange.Ams.AiService;

/// <summary>
/// AI 服务未配置异常——框架初始化时无任何有效 AI 服务时抛出（预期状态，非故障）。
/// 继承 <see cref="InvalidOperationException"/> 保持向后兼容。
/// UI 层据此区分"AI 服务未配置"（弹专门提示窗）与其他启动故障。
/// </summary>
public sealed class AiServicesNotConfiguredException : InvalidOperationException
{
    public AiServicesNotConfiguredException(string message) : base(message) { }

    public AiServicesNotConfiguredException(string message, Exception? innerException)
        : base(message, innerException) { }
}
