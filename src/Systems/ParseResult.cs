namespace Orange.Ams.Systems;

using Orange.Ams.Context;

/// <summary>
/// 回复解析结果数据类——供 RunFlowSystem 控制权交换判定。
/// </summary>
public sealed class ParseResult
{
    /// <summary>是否有工具调用。</summary>
    public bool HasToolCalls { get; }

    /// <summary>本轮回复的解析结果条目。</summary>
    public ParseResultEntry Entry { get; }

    public ParseResult(bool hasToolCalls, ParseResultEntry entry)
    {
        HasToolCalls = hasToolCalls;
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
    }
}
