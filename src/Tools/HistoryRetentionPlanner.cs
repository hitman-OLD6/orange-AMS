namespace Orange.Ams.Tools;

using Orange.Ams.Context;
using Orange.Ams.Context.Records;

/// <summary>
/// 滚动保留规划器--计算对话历史中应被屏蔽（不注入给 agent）的 ToolCallId 集合。
/// 按 tool 独立滚动窗口：已标注 HistoryRetentionCount（>0）的工具，在对话历史中的调用
/// 超过保留个数时，最旧的超出部分（call + result 成对）在上下文视图中被屏蔽。
/// 纯无状态计算：输入条目序列 + 工具解析器，输出被屏蔽的 ToolCallId 集合。
/// </summary>
public static class HistoryRetentionPlanner
{
    /// <summary>
    /// 计算应被屏蔽的 ToolCallId 集合。
    /// </summary>
    /// <param name="entries">对话历史的解析结果条目序列（顺序 = 时间顺序，从旧到新）。</param>
    /// <param name="toolResolver">按工具名解析 ToolFunction（用于读取 HistoryRetentionCount），解析不到视为未声明（0=不限制）。</param>
    /// <returns>被屏蔽的 ToolCallId 集合（超限的最旧调用）。</returns>
    public static HashSet<string> ComputeMaskedToolCallIds(
        IEnumerable<ParseResultEntry> entries,
        Func<string, ToolFunction?> toolResolver)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(toolResolver);

        var masked = new HashSet<string>();
        // tool 名 -> 保留个数（缓存解析结果，避免每条目重复查）
        var retentionByTool = new Dictionary<string, int>();
        // tool 名 -> 调用序列（toolCallId，按条目顺序累积，时间从旧到新）
        var callsByTool = new Dictionary<string, List<string>>();

        foreach (var entry in entries)
        {
            // GetToolRecords 返回 Dictionary.Values（顺序不确定），按 ToolCallId 稳定排序保证确定性
            var ordered = entry.GetToolRecords()
                .Select(p => p.Call)
                .OrderBy(c => c.ToolCallId, StringComparer.Ordinal);

            foreach (var call in ordered)
            {
                if (!callsByTool.TryGetValue(call.FunctionName, out var list))
                {
                    list = new List<string>();
                    callsByTool[call.FunctionName] = list;
                }
                list.Add(call.ToolCallId);
            }
        }

        foreach (var (functionName, calls) in callsByTool)
        {
            if (!retentionByTool.TryGetValue(functionName, out var retention))
            {
                retention = toolResolver(functionName)?.HistoryRetentionCount ?? 0;
                retentionByTool[functionName] = retention;
            }

            // 0 = 不限制；未超限不屏蔽
            if (retention <= 0 || calls.Count <= retention)
                continue;

            // 最旧的 (count - retention) 个调用被屏蔽（calls 按时间顺序累积）
            var toMask = calls.Count - retention;
            for (var i = 0; i < toMask; i++)
                masked.Add(calls[i]);
        }

        return masked;
    }
}
