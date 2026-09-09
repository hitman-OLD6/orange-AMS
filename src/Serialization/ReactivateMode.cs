namespace Orange.Ams.Serialization;

/// <summary>
/// 唤醒模式——读档唤醒时如何处理委托内容（ADR 0025）。
/// </summary>
public enum ReactivateMode
{
    /// <summary>替换——用新委托内容重建 DelegationModule，丢弃原委托上下文。</summary>
    Replace,

    /// <summary>注入——保留原委托，向 ConversationModule 追加注入消息（修正/补充/新任务）。</summary>
    Inject,
}
