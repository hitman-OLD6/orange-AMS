namespace Orange.Ams.AiService;

/// <summary>
/// Token 用量数据（sealed 纯数据值）。
/// </summary>
public sealed class AiUsage
{
    public int InputTokens { get; }
    public int OutputTokens { get; }
    public int? ThinkingTokens { get; }

    public AiUsage(int inputTokens, int outputTokens, int? thinkingTokens = null)
    {
        InputTokens = inputTokens;
        OutputTokens = outputTokens;
        ThinkingTokens = thinkingTokens;
    }
}
