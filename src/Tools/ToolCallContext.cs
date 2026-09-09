namespace Orange.Ams.Tools;

/// <summary>工具执行上下文（工具只读使用）。纯一次性快照，构建前生成，调用后销毁。</summary>
public sealed class ToolCallContext
{
    /// <summary>工具调用 ID。</summary>
    public string ToolCallId { get; }

    /// <summary>已反序列化的参数字典。</summary>
    public IReadOnlyDictionary<string, object?> Arguments { get; }

    /// <summary>Agent 引用（访问模块数据）。</summary>
    public Agent Agent { get; }

    /// <summary>
    /// 所属 layer 标识（ADR 0027，可空——自动分配 layer 时为 null）。
    /// 从 ToolCallHandle.Layer 注入。委托工具据此把 layerId 写入 DelegationBackendModule.LayerId，
    /// 建立委托 layer ↔ DelegationBackendModule 关联，供读档恢复编排使用。
    /// </summary>
    public string? LayerId { get; }

    /// <summary>
    /// 所属 ParseResultEntry 的 BuildId（可空——非工具调用场景为 null）。
    /// 从 ToolCallHandle.OwnerEntry.BuildId 注入。FileWindowModule 据此追踪窗口内容注入位置。
    /// </summary>
    public string? ParseEntryBuildId { get; }

    public ToolCallContext(
        string toolCallId,
        IReadOnlyDictionary<string, object?> arguments,
        Agent agent,
        string? layerId = null,
        string? parseEntryBuildId = null)
    {
        ToolCallId = toolCallId ?? throw new ArgumentNullException(nameof(toolCallId));
        Arguments = arguments ?? throw new ArgumentNullException(nameof(arguments));
        Agent = agent ?? throw new ArgumentNullException(nameof(agent));
        LayerId = layerId;
        ParseEntryBuildId = parseEntryBuildId;
    }

    /// <summary>获取参数值并强转为指定类型。</summary>
    public T? GetArgument<T>(string name)
    {
        if (Arguments.TryGetValue(name, out var value))
        {
            if (value is T typed)
                return typed;

            // JsonElement → 目标类型
            if (value is System.Text.Json.JsonElement jsonElem)
            {
                var targetType = typeof(T);
                var underlying = Nullable.GetUnderlyingType(targetType);
                targetType = underlying ?? targetType;
                return (T?)System.Text.Json.JsonSerializer.Deserialize(jsonElem.GetRawText(), targetType);
            }
        }
        return default;
    }
}
