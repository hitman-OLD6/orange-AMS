namespace Orange.Ams;

/// <summary>
/// 流程暂停事件--无数据单例，流程进入暂停态（PausedStep 替换当前步骤）时发出。
/// 供 UI 刷新「已暂停」状态。见 src/Systems/CONTEXT.md「暂停」。
/// 可选构造元数据（暂停目标步骤 Id）作为可选扩展字段，本阶段按无数据单例实现（Q3=a）。
/// </summary>
public sealed class FlowPausedEvent : FlowEvent
{
    /// <summary>单例实例。</summary>
    public static FlowPausedEvent Instance { get; } = new();

    private FlowPausedEvent() { }
}
