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

    /// <summary>默认实例——MaxTokens=null（跟随 [max_tokens 覆盖链]，见 AiService/CONTEXT.md）。</summary>
    public static AiRequestOptions Default => new(0.7, null, null);
}
