namespace Orange.Ams;

/// <summary>
/// 路由关键词——角色声明的 AI 服务选择规则，用于把请求路由到符合要求的 AI 服务（替代旧的服务评分 lambda）。
/// </summary>
public enum RoutingKeyword
{
    /// <summary>最强——全局（含被独占服务）质量最高者，接受废弃缓存。强制缓存优先=false。</summary>
    Max,

    /// <summary>高质量——可用服务池内质量最高者；池内所有服务质量均 &lt;5 时等效最强。</summary>
    HighQuality,

    /// <summary>性价比——可用服务池内 quality−cost 最大者。</summary>
    Value,

    /// <summary>最低——可用服务池内 cost 最低者。</summary>
    Cheapest,
}
