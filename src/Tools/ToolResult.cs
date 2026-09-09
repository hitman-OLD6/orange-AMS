using System.Text.Encodings.Web;
using System.Text.Json;

using Orange.Ams.Context.Records;

namespace Orange.Ams.Tools;

/// <summary>工具执行状态枚举（ADR 0024）。</summary>
public enum ToolResultStatus
{
    /// <summary>挂起——工具未完成（预写入占位结果）。</summary>
    Pending,
    /// <summary>成功。</summary>
    Success,
    /// <summary>执行失败。</summary>
    Error,
    /// <summary>超时。</summary>
    Timeout
}

/// <summary>工具执行结果（无论成功或失败）。</summary>
public sealed class ToolResult
{
    /// <summary>结果 JSON 序列化选项：不转义非 ASCII（错误/超时消息中文原文透传 agent/UI 可读，I3-a）。</summary>
    internal static readonly JsonSerializerOptions ResultJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>工具调用 ID（与 ToolCallRecord.ToolCallId 对应）。</summary>
    public string ToolCallId { get; }

    /// <summary>执行状态（ADR 0024：替代原 IsError bool）。</summary>
    public ToolResultStatus Status { get; }

    /// <summary>结果 JSON payload（成功时业务数据 JSON，失败时错误描述 JSON，挂起时为 {"status":"pending"}）。</summary>
    public string ResultJson { get; }

    /// <summary>错误描述文本（仅 Status=Error 时有值）。</summary>
    public string? ErrorMessage { get; }

    public ToolResult(string toolCallId, string resultJson, ToolResultStatus status, string? errorMessage = null)
    {
        ToolCallId = toolCallId ?? throw new ArgumentNullException(nameof(toolCallId));
        ResultJson = resultJson ?? throw new ArgumentNullException(nameof(resultJson));
        Status = status;
        ErrorMessage = errorMessage;
    }

    /// <summary>成功结果的快捷构造。</summary>
    public static ToolResult Success(string toolCallId, string resultJson)
        => new(toolCallId, resultJson, ToolResultStatus.Success);

    /// <summary>错误结果的快捷构造。</summary>
    public static ToolResult Error(string toolCallId, string errorMessage)
        => new(toolCallId, JsonSerializer.Serialize(new { error = errorMessage }, ResultJsonOptions), ToolResultStatus.Error, errorMessage);

    /// <summary>挂起结果的快捷构造（ADR 0024：预写入占位结果）。</summary>
    public static ToolResult Pending(string toolCallId)
        => new(toolCallId, """{"status":"pending"}""", ToolResultStatus.Pending);

    /// <summary>超时结果的快捷构造（ADR 0024）。</summary>
    public static ToolResult Timeout(string toolCallId, string? message = null)
        => new(toolCallId, JsonSerializer.Serialize(new { status = "timeout", error = message ?? "工具执行超时" }, ResultJsonOptions), ToolResultStatus.Timeout, message);

    /// <summary>产出 ToolResultRecord（供写入 ParseResultEntry）。Id 规则见决策 74。</summary>
    /// <param name="buildId">所属 ParseResultEntry 的 BuildId。</param>
    /// <param name="createdAt">生成时间戳。</param>
    /// <param name="ownerRoleId">归属 RoleId（继承 CallRecord 的 OwnerRoleId，S1-Q1=A）。</param>
    public ToolResultRecord ProduceResultRecord(string buildId, DateTime createdAt, string ownerRoleId = "")
    {
        var id = $"{buildId}#result-{ToolCallId}";
        return new ToolResultRecord(
            id: id,
            toolCallId: ToolCallId,
            resultJson: ResultJson,
            status: Status,
            createdAt: createdAt,
            ownerRoleId: ownerRoleId);
    }
}
