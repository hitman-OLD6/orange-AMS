namespace Orange.Ams.Tools;

/// <summary>
/// 单个 layer 的状态封装（ADR 0026）。
/// 字段：Handles（Handle 列表）+ TotalCount（Handle 总数，layer 创建时为 0，RegisterToolCall 递增）
/// + CompletedCount（已完成 Handle 数，Handle 完成时递增）+ IsAsync（是否异步，async_exec 标记）。
/// IsLayerComplete 判定 = CompletedCount == TotalCount。
/// </summary>
internal sealed class LayerState
{
    /// <summary>该 layer 下所有 Handle。</summary>
    public List<ToolCallHandle> Handles { get; } = new();

    /// <summary>Handle 总数（RegisterToolCall 时递增，ADR 0026）。</summary>
    public int TotalCount { get; set; }

    /// <summary>已完成 Handle 数（Handle 完成时递增，ADR 0026）。</summary>
    public int CompletedCount { get; set; }

    /// <summary>是否异步 layer（async_exec 标记，ADR 0026）。异步 layer 完成投递 LayerIdleSignal 而非 LayerCompleteSignal。</summary>
    public bool IsAsync { get; set; }

    /// <summary>
    /// 层完成回调（运行时态，不序列化）。在层所有 Handle 完成且信号投递后调用。
    /// 供 AnswerComplete 注册延迟解除子 agent 阻塞，确保 LayerIdleSignal 先入 Channel 再 TrySetResult。
    /// </summary>
    public Action? OnLayerCompleted { get; set; }
}

/// <summary>
/// 阻塞执行表快照条目（ADR 0027）——存档时从 ToolRegistryModule.GetLayerSnapshots() 拉取。
/// 仅含 pending Handle 的 layer 入表。读档后供 ArchiveSystem.RestoreFlowStateAsync 分类恢复。
/// </summary>
public sealed record LayerSnapshot(string LayerId, bool IsAsync, IReadOnlyList<string> PendingToolCallIds);
