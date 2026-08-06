namespace Orange.Ams.AiService;

/// <summary>
/// AI 请求选项——agent 级默认请求参数。
/// </summary>
public sealed class AiRequestOptions
{
    public double Temperature { get; }
    public int? MaxTokens { get; }
    public double? TopP { get; }

    public AiRequestOptions(double temperature, int? maxTokens, double? topP)
    {
        Temperature = temperature;
        MaxTokens = maxTokens;
        TopP = topP;
    }

    public static AiRequestOptions Default => new(0.7, 16384, null);
}
