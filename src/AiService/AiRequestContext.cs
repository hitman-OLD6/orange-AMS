namespace Orange.Ams.AiService;

/// <summary>
/// AI 请求上下文--服务选择的输入参数，承载本次请求的 role/agent 标识和文本量。
/// </summary>
public sealed class AiRequestContext
{
    /// <summary>发起请求的 Role ID（来自 RoleModule.RoleId）。</summary>
    public string RoleId { get; }

    /// <summary>发起请求的 Agent ID（来自 Agent.Id，GUID 字符串）。</summary>
    public string AgentId { get; }

    /// <summary>本次请求的文本量（所有消息的所有 Fragment 内容字符数总和）。</summary>
    public int TextVolume { get; }

    /// <summary>本次请求的模态过滤参数（所需模态接口类型集合），null 或空表示无模态要求。</summary>
    public IReadOnlySet<Type>? RequiredModalities { get; }

    /// <summary>路由关键词（来自 RoleDefinition.Keyword）。</summary>
    public RoutingKeyword Keyword { get; }

    /// <summary>缓存优先（来自 RoleDefinition.CachePreferring）。</summary>
    public bool CachePreferring { get; }

    public AiRequestContext(string roleId, string agentId, int textVolume,
        IReadOnlySet<Type>? requiredModalities = null,
        RoutingKeyword keyword = RoutingKeyword.Value,
        bool cachePreferring = false)
    {
        RoleId = roleId ?? throw new ArgumentNullException(nameof(roleId));
        AgentId = agentId ?? throw new ArgumentNullException(nameof(agentId));
        TextVolume = textVolume;
        RequiredModalities = requiredModalities;
        Keyword = keyword;
        CachePreferring = cachePreferring;
    }
}
