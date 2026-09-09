namespace Orange.Ams.AiService;

/// <summary>
/// AI 重试策略——agent 级重试配置。
/// </summary>
public sealed class AiRetryPolicy
{
    public int MaxRetries { get; }
    public double BaseDelaySeconds { get; }
    public double MaxDelaySeconds { get; }

    public AiRetryPolicy(int maxRetries = 3, double baseDelaySeconds = 1, double maxDelaySeconds = 60)
    {
        MaxRetries = maxRetries;
        BaseDelaySeconds = baseDelaySeconds;
        MaxDelaySeconds = maxDelaySeconds;
    }

    public static AiRetryPolicy Default => new();

    /// <summary>计算重试延迟。429 优先用 Retry-After 头，否则指数退避。</summary>
    public TimeSpan GetDelay(int retryCount, TimeSpan? retryAfter)
    {
        if (retryAfter.HasValue)
            return retryAfter.Value;

        // M3 修复：修正指数退避公式（原 Math.Pow(1, n) 恒为 1）
        var delay = BaseDelaySeconds * Math.Pow(2, retryCount - 1);
        delay = Math.Min(delay, MaxDelaySeconds);
        return TimeSpan.FromSeconds(delay);
    }
}
