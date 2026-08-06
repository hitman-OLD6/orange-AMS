namespace Orange.Ams.AiService;

/// <summary>
/// AI 服务异常——client 翻译服务商特有异常后抛出，携带错误分类供重试层和决策层处理。
/// </summary>
public class AiServiceException : Exception
{
    /// <summary>服务 ID（client 翻译时可能为空，由 AiService 覆盖）。</summary>
    public string ServiceId { get; }

    /// <summary>错误分类。</summary>
    public AiErrorCategory Category { get; }

    /// <summary>429 的 Retry-After 头（由 client 从 HTTP 响应头解析填入）。</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>重试耗尽标记。</summary>
    public bool IsRetryExhausted { get; init; }

    public AiServiceException(string serviceId, string message, Exception? innerException,
        AiErrorCategory category, TimeSpan? retryAfter = null)
        : base($"服务 [{serviceId}] 错误: {message}", innerException)
    {
        ServiceId = serviceId;
        Category = category;
        RetryAfter = retryAfter;
    }
}
