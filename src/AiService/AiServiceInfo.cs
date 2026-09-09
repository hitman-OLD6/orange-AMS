namespace Orange.Ams.AiService;

/// <summary>
/// AI 服务信息——服务的只读描述，供优先级规则计算。
/// </summary>
public sealed class AiServiceInfo
{
    public string ServiceId { get; }
    public string Provider { get; }
    public double Quality { get; }
    public double Cost { get; }
    public bool CachePreferring { get; }

    public AiServiceInfo(string serviceId, string provider, double quality, double cost, bool cachePreferring = false)
    {
        ServiceId = serviceId ?? throw new ArgumentNullException(nameof(serviceId));
        Provider = provider ?? throw new ArgumentNullException(nameof(provider));
        Quality = quality;
        Cost = cost;
        CachePreferring = cachePreferring;
    }
}
