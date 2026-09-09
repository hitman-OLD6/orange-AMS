namespace Orange.Ams.Systems;

using Orange.Ams.Context;
using Orange.Ams.Tools;

/// <summary>
/// 回复解析结果数据类——供 RunFlowSystem 控制权交换判定（步骤机下供 ParseStep 判定下一步）。
/// </summary>
public sealed class ParseResult
{
    /// <summary>是否有工具调用。</summary>
    public bool HasToolCalls { get; }

    /// <summary>本轮回复的解析结果条目。</summary>
    public ParseResultEntry Entry { get; }

    /// <summary>本轮解析创建的工具调用句柄（P3：ParseStep 登记活跃句柄名单用）。无工具调用时为空。</summary>
    public IReadOnlyList<ToolCallHandle> ToolHandles { get; }

    public ParseResult(bool hasToolCalls, ParseResultEntry entry, IReadOnlyList<ToolCallHandle>? toolHandles = null)
    {
        HasToolCalls = hasToolCalls;
        Entry = entry ?? throw new ArgumentNullException(nameof(entry));
        ToolHandles = toolHandles ?? Array.Empty<ToolCallHandle>();
    }
}
