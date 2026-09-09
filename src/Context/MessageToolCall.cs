namespace Orange.Ams;

/// <summary>
/// Message 上的工具调用数据单元（sealed 纯数据值）。
/// 与 Message 同级，因 Message.ToolCalls 属性直接引用。
/// </summary>
public sealed class MessageToolCall
{
    /// <summary>工具调用 ID（LLM 生成）。</summary>
    public string Id { get; }

    /// <summary>函数名。</summary>
    public string FunctionName { get; }

    /// <summary>参数 JSON。</summary>
    public string ArgumentsJson { get; }

    public MessageToolCall(string id, string functionName, string argumentsJson)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        FunctionName = functionName ?? throw new ArgumentNullException(nameof(functionName));
        ArgumentsJson = argumentsJson ?? throw new ArgumentNullException(nameof(argumentsJson));
    }
}
