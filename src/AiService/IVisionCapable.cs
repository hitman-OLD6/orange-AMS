namespace Orange.Ams.AiService;

/// <summary>
/// 视觉模态接口--AI 服务 client 额外实现的独立接口，声明该 client 支持视觉输入能力。
/// client 在发送请求前调用此方法，将占位 message 替换为符合服务商协议的视觉 message。
/// </summary>
public interface IVisionCapable
{
    /// <summary>
    /// 将 messages 中的视觉占位 message 替换为符合服务商协议的 message（如 OpenAI: content 数组含 image_url data URI base64 + text prompt）。
    /// 原地修改 messages 列表。
    /// </summary>
    /// <param name="messages">可变消息列表，client 原地编辑。</param>
    /// <param name="entries">视觉拓展模态条目列表（含原始图片数据 + GUID）。</param>
    void ApplyVisionContent(List<Message> messages, IReadOnlyList<ExtendedModalityEntry> entries);
}
