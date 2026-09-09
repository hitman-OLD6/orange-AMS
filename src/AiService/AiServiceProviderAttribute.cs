namespace Orange.Ams.AiService;

/// <summary>
/// AI 服务提供者特性——标注 IAiServiceClient 实现类，声明其 provider 名称。
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class AiServiceProviderAttribute : Attribute
{
    public string ProviderName { get; }

    public AiServiceProviderAttribute(string providerName)
    {
        ProviderName = providerName ?? throw new ArgumentNullException(nameof(providerName));
    }
}
