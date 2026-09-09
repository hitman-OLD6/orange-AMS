namespace Orange.Ams.Bridges;

using Orange.Ams.AiService;
using Orange.Ams.Context;

/// <summary>
/// 输出渲染抽象接口——桥接 System 只编排"何时展示"，renderer 负责"如何展示"。
/// 接收 ParseResultEntry，自己决定展示逻辑。未来 GUI renderer 只需换实现。
/// </summary>
public interface IOutputRenderer
{
    /// <summary>渲染一轮回复（assistant content + tool calls）。</summary>
    void RenderReply(ParseResultEntry entry);

    /// <summary>渲染流程错误。</summary>
    void RenderError(Exception error);

    /// <summary>流式开始时调用（renderer 可初始化状态）。</summary>
    void OnStreamStart();

    /// <summary>每个增量 chunk 调用。</summary>
    void OnStreamChunk(AiStreamChunk chunk);

    /// <summary>流式结束时调用（renderer 可收尾）。</summary>
    void OnStreamEnd();
}
