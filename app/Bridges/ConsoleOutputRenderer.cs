using Orange.Ams.Tools;

namespace Orange.Ams.Bridges;

using Orange.Ams.AiService;
using Orange.Ams.Context;

/// <summary>
/// IOutputRenderer 的 Console 实现——Playground 注入。
/// 从 ParseResultEntry 提取 assistant content + tool calls，格式化输出到 Console。
/// 使用 ANSI 转义序列实现颜色区分：思考暗色、正文默认、工具调用多色标记。
/// ADR 0029：从内核迁移到 app 层。
/// </summary>
public sealed class ConsoleOutputRenderer : IOutputRenderer
{
    // ── ANSI 颜色常量 ──────────────────────────────────────────
    private const string Reset    = "\x1b[0m";
    private const string Dim      = "\x1b[2m";
    private const string DarkGray = "\x1b[90m";
    private const string Cyan     = "\x1b[36m";
    private const string Green    = "\x1b[32m";
    private const string Red      = "\x1b[31m";
    private const string Yellow   = "\x1b[33m";

    private enum StreamState { None, Thinking, Content }

    private StreamState _streamState = StreamState.None;
    private bool _contentStreamed;

    /// <inheritdoc/>
    public void RenderReply(ParseResultEntry entry)
    {
        var toolRecords = entry.GetToolRecords();

        // 非流式模式：输出 thinking + content（流式模式已通过 OnStreamChunk 输出，跳过）
        if (!_contentStreamed)
        {
            var thinking = entry.AssistantRecord?.ThinkingContent;
            var hasThinking = !string.IsNullOrEmpty(thinking);
            if (hasThinking)
            {
                Console.WriteLine($"{Yellow}[思考]{Reset} {Dim}{thinking}{Reset}");
            }

            var content = entry.AssistantRecord?.Content;
            if (!string.IsNullOrEmpty(content))
            {
                // 思考 → 正文之间加空行分隔
                if (hasThinking)
                    Console.WriteLine();
                Console.WriteLine($"{Yellow}AI>{Reset} {content}");
            }
            else if (toolRecords.Count == 0)
            {
                Console.WriteLine($"{Yellow}AI>{Reset} (无回复内容)");
            }
        }

        // 工具调用始终输出（流式/非流式均如此），显示顺序：content 之后
        foreach (var (call, result) in toolRecords)
        {
            var fnName   = $"{Cyan}{call.FunctionName}{Reset}";
            var fnArgs   = $"{DarkGray}{Truncate(call.ArgumentsJson, 100)}{Reset}";
            Console.WriteLine($"  {Yellow}[工具]{Reset} {fnName}({fnArgs})");

            if (result != null)
            {
                if (result.Status == ToolResultStatus.Error)
                {
                    var errResult = $"{Red}{Truncate(result.ResultJson, 200)}{Reset}";
                    Console.WriteLine($"  {Yellow}[错误]{Reset} {errResult}");
                }
                else if (result.Status == ToolResultStatus.Timeout)
                {
                    var timeoutResult = $"{Red}{Truncate(result.ResultJson, 200)}{Reset}";
                    Console.WriteLine($"  {Yellow}[超时]{Reset} {timeoutResult}");
                }
                else if (result.Status == ToolResultStatus.Pending)
                {
                    Console.WriteLine($"  {Yellow}[结果]{Reset} (执行中...)");
                }
                else
                {
                    var okResult = $"{Green}{Truncate(result.ResultJson, 200)}{Reset}";
                    Console.WriteLine($"  {Yellow}[结果]{Reset} {okResult}");
                }
            }
            else
            {
                Console.WriteLine($"  {Yellow}[结果]{Reset} (执行中...)");
            }
        }

        Console.WriteLine();
        _contentStreamed = false;
    }

    /// <inheritdoc/>
    public void RenderError(Exception error)
    {
        var msg = error.GetBaseException().Message;
        // 展开 AggregateException 内部异常
        if (error is AggregateException ae && ae.InnerExceptions.Count > 0)
            msg = ae.InnerExceptions[0].GetBaseException().Message;
        Console.WriteLine($"{Red}[错误] {msg}{Reset}");
        Console.WriteLine();
    }

    /// <inheritdoc/>
    public void OnStreamStart()
    {
        _streamState = StreamState.None;
        _contentStreamed = false;
    }

    /// <inheritdoc/>
    public void OnStreamChunk(AiStreamChunk chunk)
    {
        switch (chunk.Type)
        {
            case AiStreamChunkType.Thinking:
                if (_streamState != StreamState.Thinking)
                {
                    if (_streamState == StreamState.Content)
                        Console.WriteLine(); // Content → Thinking 换行
                    Console.Write($"{Yellow}[思考]{Reset} {Dim}");
                }
                Console.Write(chunk.Delta);
                _streamState = StreamState.Thinking;
                _contentStreamed = true;
                break;

            case AiStreamChunkType.Content:
                if (_streamState != StreamState.Content)
                {
                    if (_streamState == StreamState.Thinking)
                    {
                        // Thinking → Content：先关闭 dim，再输出空行分隔
                        Console.Write(Reset);
                        Console.WriteLine();
                        Console.WriteLine(); // 额外空行分隔思考与正文
                    }
                    Console.Write($"{Yellow}AI>{Reset} ");
                }
                Console.Write(chunk.Delta);
                _streamState = StreamState.Content;
                _contentStreamed = true;
                break;

            case AiStreamChunkType.Done:
                // Done 不做输出
                break;

            case AiStreamChunkType.Reset:
                // 网络波动重试：静默重置流状态，重试内容从头输出（控制台无法撤回已打印文本）
                if (_streamState == StreamState.Thinking)
                    Console.Write(Reset); // 关闭残留的 dim 样式
                if (_contentStreamed)
                    Console.WriteLine(); // 结束旧内容行
                _streamState = StreamState.None;
                _contentStreamed = false;
                break;
        }
    }

    /// <inheritdoc/>
    public void OnStreamEnd()
    {
        if (_streamState == StreamState.Thinking)
            Console.Write(Reset); // 关闭残留的 dim 样式
        if (_contentStreamed)
            Console.WriteLine(); // 结束最后一行
        _streamState = StreamState.None;
    }

    private static string Truncate(string text, int maxLength)
    {
        if (text.Length <= maxLength)
            return text;
        return text[..maxLength] + "...";
    }
}
