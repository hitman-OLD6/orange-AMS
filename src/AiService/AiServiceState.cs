namespace Orange.Ams.AiService;

/// <summary>
/// AI 服务状态。
/// </summary>
public enum AiServiceState
{
    /// <summary>可用。</summary>
    Available,

    /// <summary>冷却中（Transient 错误后临时不可用）。</summary>
    CoolingDown,

    /// <summary>永久不可用（ServiceUnavailable 错误后标记）。</summary>
    PermanentlyUnavailable
}
