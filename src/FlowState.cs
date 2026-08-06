namespace Orange.Ams;

/// <summary>
/// Agent 流程状态枚举——RunFlowSystem 维护并暴露的当前流程状态。
/// 取代原 _isFlowIdle bool 的隐式表达。
/// Archived 不属于 FlowState（归档 agent 不运行流程）。
/// UI 侧 <see cref="UI.Signals.AgentNodeState"/> 从 FlowState + IsArchived 组合映射。
/// </summary>
public enum FlowState
{
    /// <summary>空闲——等待用户输入。IsFlowIdle == true 时的状态。</summary>
    Idle,

    /// <summary>运行中——while 循环中（构建上下文-请求API-解析回复）。</summary>
    Running,

    /// <summary>等待阻塞层——有工具调用 pending 或存在未完成阻塞 layer，等待 LayerCompleteSignal。</summary>
    WaitingLayer,
}
