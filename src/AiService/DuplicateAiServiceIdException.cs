namespace Orange.Ams.AiService;

/// <summary>
/// AI 服务 ID 重复异常——加载/重载时检测到 serviceId 重复抛出的异常（配置错误，非故障）。
/// 继承 <see cref="InvalidOperationException"/> 保持向后兼容。
/// 初始化时 fast-fail 终止启动；重载时保留旧配置不中断运行。
/// </summary>
public sealed class DuplicateAiServiceIdException : InvalidOperationException
{
    public DuplicateAiServiceIdException(string message) : base(message) { }

    public DuplicateAiServiceIdException(string message, Exception? innerException)
        : base(message, innerException) { }
}
