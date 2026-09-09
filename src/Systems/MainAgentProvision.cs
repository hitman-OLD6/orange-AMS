namespace Orange.Ams.Systems;

/// <summary>
/// 主 agent 间委托通道的 app 层供应回调（S2，2026-08-24）。
/// 内核侧主通道服务（<see cref="MainAgentDelegationService"/>）无法直接创建/激活常规 AT
/// （需桥接工厂 + 宿主环境），故经此静态回调注入（沿用 ReflectionRuntime.StartRequested 静态回调先例）。
/// 由宿主层（app 层 OrangeApp.Initialize，或 UI/Playground 各自）注册。
/// </summary>
public static class MainAgentProvision
{
    /// <summary>新建主 agent AT（声明入口角色）。参数 roleId；返回新建的活跃主 agent。</summary>
    public static Func<string, Agent?>? CreateRequested;

    /// <summary>激活归档主 agent AT（按 agentId 查 index 找 LatestArchiveId 激活）。返回激活的主 agent。</summary>
    public static Func<Guid, Agent?>? ActivateRequested;
}
