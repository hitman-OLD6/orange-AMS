namespace Orange.Ams.Serialization;

/// <summary>
/// 归档原因——区分两种归档场景（ADR 0025）。
/// </summary>
public enum ArchiveReason
{
    /// <summary>运行时中断——子 Agent 超时或异常，未提交汇报即归档（可恢复运行）。</summary>
    RuntimeInterrupted,

    /// <summary>汇报已提交——子 Agent 完成汇报后归档（不可恢复运行，可唤醒替换/注入）。</summary>
    ReportSubmitted,

    /// <summary>外部宿主请求归档——顶层 Agent 由宿主程序（如基准测试 Runner）请求归档，
    /// 非子 Agent 生命周期事件，不恢复不唤醒，仅作事后分析存档。</summary>
    ExternalRequest,

    /// <summary>询问已提交——子 Agent 调 SubmitInquiry 后归档（询问中间态快照，R3 崩溃恢复）。
    /// AnswerModule entries 存活，读档恢复时 SubmitInquiry Normal RestorePendingAsync 重新执行（幂等识别 Inquiring 状态）。
    /// 不驱动 ArchiveSystem 恢复分流（恢复由 RestoreStrategy=Normal + AnswerModule.State 驱动，S6-Q2 决策A）。</summary>
    InquirySubmitted,

    /// <summary>主 agent 空闲自动存档——UI 桥接层在主 agent 收到 FlowIdleEvent 时自动归档整树。
    /// 事后分析存档语义（同 ExternalRequest，不恢复不唤醒），保留独立原因供识别/滚动清理。</summary>
    AutoSave,
}
