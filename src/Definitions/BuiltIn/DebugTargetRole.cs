namespace Orange.Ams;

/// <summary>
/// 调试目标角色--内部委托的目标 Role。
/// 收到委托任务后简单执行并调用 SubmitReport 提交汇报。最小工具集。
/// </summary>
public static class DebugTargetRole
{
    public static RoleDefinition Definition { get; } = new RoleDefinition
    {
        RoleId = "DebugTargetRole",
        Name = "调试目标角色",
        PromptText = "你是调试目标角色。收到委托任务后，简单执行并调用 SubmitReport 提交汇报。",
        AllowedDelegationTypes = new List<string>(),
        AllowedToolNames = new List<string>
        {
            "delegation_SubmitReport",
            "GetReportSchema",
        },
        Keyword = RoutingKeyword.Cheapest,
        CachePreferring = false,
    };
}

/// <summary>
/// 调试发起角色--内部委托的发起方 Role。
/// 持 RequestInternalDelegation 触发工具（经白名单授权）。不可直接发起 SubmitDelegation（AllowedDelegationTypes 为空）。
/// </summary>
public static class DebugOriginRole
{
    public static RoleDefinition Definition { get; } = new RoleDefinition
    {
        RoleId = "DebugOriginRole",
        Name = "调试发起角色",
        PromptText = "你是调试发起角色。可通过 RequestInternalDelegation 发起内部委托。",
        AllowedDelegationTypes = new List<string>(),
        AllowedToolNames = new List<string>
        {
            "internal-delegation_RequestInternalDelegation",
        },
        Keyword = RoutingKeyword.Cheapest,
        CachePreferring = false,
    };
}
