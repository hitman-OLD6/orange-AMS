namespace Orange.Ams.Tools;

/// <summary>
/// 单个 layer 的状态封装（ADR 0026）。
/// 字段：Handles（Handle 列表）+ TotalCount（Handle 总数，layer 创建时为 0，RegisterToolCall 递增）
/// + CompletedCount（已完成 Handle 数，Handle 完成时递增）。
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

    /// <summary>是否异步 layer（ADR 0026；async_exec 工具已封存，恒 false）。</summary>
    public bool IsAsync { get; set; }

    /// <summary>
    /// 层完成回调（运行时态，不序列化）。在层所有 Handle 完成后调用。
    /// 供 AnswerComplete 注册延迟解除子 agent 阻塞。
    /// </summary>
    public Action? OnLayerCompleted { get; set; }
}
