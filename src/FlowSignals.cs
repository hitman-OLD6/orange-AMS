namespace Orange.Ams;

/// <summary>
/// 流程信号 sealed 子类聚合——UserInputSignal/LayerCompleteSignal/RoleSwitchSignal。
/// ADR 0026：ToolUpdateSignal 废弃 → LayerCompleteSignal（携带 LayerId，layer 级投递）。
/// </summary>
public sealed class UserInputSignal : FlowSignal
{
    /// <summary>原始用户输入内容。</summary>
    public string Content { get; }

    public UserInputSignal(string content)
    {
        Content = content ?? throw new ArgumentNullException(nameof(content));
    }
}

/// <summary>
/// layer 完成信号——携带 LayerId（ADR 0026）。
/// 语义为"一个阻塞 layer 的所有工具已完成"——阻塞 layer 的最后一个 Handle 完成时投递。
/// 异步 layer（被 async_exec 标记）完成不投递。RunFlowSystem 收到后检查 _isFlowIdle 判定是否触发新一轮。
/// </summary>
public sealed class LayerCompleteSignal : FlowSignal
{
    /// <summary>完成的 layer 标识。</summary>
    public string LayerId { get; }

    public LayerCompleteSignal(string layerId)
    {
        LayerId = layerId ?? throw new ArgumentNullException(nameof(layerId));
    }
}

/// <summary>
/// 异步层完成信号--携带 LayerId。
/// 语义为"一个异步 layer 的所有工具已完成，但不应触发新的 LLM 请求"。
/// 异步层（被 async_exec 或 AnswerComplete 标记）完成时投递。
/// RunFlowSystem 收到后：若无线程阻塞层 pending -> 回到 IDLE（设 _isFlowIdle=true + FlowIdleEvent）；
/// 若有阻塞层 pending -> 保持 WAITING_LAYER（等待阻塞层的 LayerCompleteSignal）。
/// </summary>
public sealed class LayerIdleSignal : FlowSignal
{
    /// <summary>完成的 layer 标识。</summary>
    public string LayerId { get; }

    public LayerIdleSignal(string layerId)
    {
        LayerId = layerId ?? throw new ArgumentNullException(nameof(layerId));
    }
}

/// <summary>Role 切换请求信号（预留）。</summary>
public sealed class RoleSwitchSignal : FlowSignal
{
    /// <summary>目标 Role 标识。</summary>
    public string TargetRoleId { get; }

    public RoleSwitchSignal(string targetRoleId)
    {
        TargetRoleId = targetRoleId ?? throw new ArgumentNullException(nameof(targetRoleId));
    }
}

/// <summary>
/// 静默重试请求信号--驱动 agent 重新发起 API 请求但不向对话历史注入任何文本。
/// 由 DelegationFlowMonitor 在 API 请求失败重试时通过 AgentFlowModule.RequestRetry() 投递。
/// RunFlowSystem 收到后：_flowState == Idle -> 设 Running + 进入 while 循环（不调 AddUserInput）；
/// 非 Idle -> 忽略（陈旧信号）。不参与归档序列化（瞬态信号）。
/// </summary>
public sealed class RetryRequestSignal : FlowSignal
{
}
