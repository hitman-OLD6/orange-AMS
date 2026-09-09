namespace Orange.Ams.AiService;

/// <summary>
/// AI 错误分类——三档硬错误。
/// </summary>
public enum AiErrorCategory
{
    /// <summary>瞬态错误（429/408/网络抖动），可重试同服务。</summary>
    Transient,

    /// <summary>服务级错误（401/403/404/5xx），降级下一优先级。</summary>
    ServiceUnavailable,

    /// <summary>全局级错误（DNS/TLS），框架终止。</summary>
    GlobalFatal
}
