using System.ComponentModel;
using System.Text.Json;

namespace Orange.Ams.Definitions.BuiltIn;

// ── POCO 表单 ──────────────────────────────────────────────

/// <summary>上下文压缩委托表单。</summary>
public class ContextCompressionForm
{
    [Description("压缩触发原因（由系统自动填充，无业务意义）")]
    public string? Reason { get; set; }
    [Description("预估压缩的目标条数（由系统自动填充）")]
    public int? EstimatedTargetEntryCount { get; set; }
    [Description("可选提示词（追加到压缩指令后）")]
    public string? PromptHint { get; set; }
}

// ── 委托类型定义 ────────────────────────────────────────────

/// <summary>
/// 上下文压缩委托--内部委托，绑定 CompressionRole。
/// 后端为 InternalDelegationBackend（同 agent 内 role 切换执行），目标 Role 为 CompressionRole。
/// 委托表单 ContextCompressionForm。汇报 CompressionResult + 通用汇报。
/// </summary>
public static class ContextCompressionDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "ContextCompression",
        Name = "上下文压缩",
        Description = "内部委托：由上下文压缩 Module 自动发起，负责压缩对话历史。",
        DelegationCategory = DelegationCategory.Delivery,
        BackendDefinitionId = "InternalDelegationBackend",
        BackendConfigJson = JsonSerializer.SerializeToNode(
            new InternalDelegationBackendConfig("CompressionRole"), DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string> { "CompressionResult" },
        FormType = typeof(ContextCompressionForm),
    };
}
