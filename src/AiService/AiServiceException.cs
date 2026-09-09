namespace Orange.Ams.AiService;

/// <summary>
/// AI 服务异常——client 翻译服务商特有异常后抛出，携带错误分类供重试层和决策层处理。
/// </summary>
public class AiServiceException : Exception
{
    private string _serviceId;
    private readonly string _detailMessage;

    /// <summary>服务 ID（client 翻译时可能为空，由 AiService 补填）。</summary>
    public string ServiceId => _serviceId;

    /// <summary>错误分类。</summary>
    public AiErrorCategory Category { get; }

    /// <summary>429 的 Retry-After 头（由 client 从 HTTP 响应头解析填入）。</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>重试耗尽标记。</summary>
    public bool IsRetryExhausted { get; init; }

    /// <summary>
    /// 动态拼接 Message：ServiceId 补填后，Message 同步更新，避免"服务 []"残留。
    /// </summary>
    public override string Message => $"服务 [{_serviceId}] 错误: {_detailMessage}";

    public AiServiceException(string serviceId, string message, Exception? innerException,
        AiErrorCategory category, TimeSpan? retryAfter = null)
        : base(message, innerException)
    {
        _serviceId = serviceId;
        _detailMessage = message;
        Category = category;
        RetryAfter = retryAfter;
    }

    /// <summary>补填 ServiceId（仅当为空时），由 AiService 在异常传播前调用。</summary>
    internal void FillServiceId(string serviceId)
    {
        if (string.IsNullOrEmpty(_serviceId) && !string.IsNullOrEmpty(serviceId))
            _serviceId = serviceId;
    }
}
