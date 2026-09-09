namespace Orange.Ams;

/// <summary>
/// 服务评分权重——Role 声明的线性权重三元组（Q/P/C）。
/// 引擎内置公式：quality * Quality - price * Price + cacheHitRate * CacheHitRate。
/// null 权重 = 引擎默认权重 (20, 15, 3.0)。
/// </summary>
public sealed class ScoringWeights
{
    /// <summary>质量权重。</summary>
    public double Quality { get; set; } = 20;

    /// <summary>价格权重。</summary>
    public double Price { get; set; } = 15;

    /// <summary>缓存命中率权重。</summary>
    public double CacheHitRate { get; set; } = 3.0;
}
