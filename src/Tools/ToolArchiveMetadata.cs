namespace Orange.Ams.Tools;

/// <summary>
/// tool 句柄归档元数据（S3/IQ5b）——储存重建该 tool 调用所需的关键数据（生成参数）。
/// tool 句柄存在时（Uninitialized 或 Running）归档不做逻辑分流：直接存元数据 + 抛弃 tool（Q3）。
/// 由 ToolRegistryModule 持有（_toolArchives，键 = ToolCallId）。
/// </summary>
public sealed record ToolArchiveMetadata
{
    /// <summary>工具调用 ID（句柄 Id）。</summary>
    public required string ToolCallId { get; init; }

    /// <summary>函数名。</summary>
    public required string FunctionName { get; init; }

    /// <summary>参数 JSON（生成参数）。</summary>
    public required string ArgumentsJson { get; init; }

    /// <summary>超时声明值（Initialize 时注入）。</summary>
    public TimeSpan Timeout { get; init; }

    /// <summary>归属 layer（重建后按 layer 注册）。</summary>
    public string? Layer { get; init; }

    /// <summary>读档后从 ConversationModule.Entries 定位 ParseResultEntry。</summary>
    public required string OwnerEntryBuildId { get; init; }
}
