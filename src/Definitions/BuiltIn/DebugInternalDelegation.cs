using System.ComponentModel;
using System.Text.Json;

namespace Orange.Ams;

/// <summary>
/// 调试内部委托--验证内部委托完整流程的调试委托类型。
/// 后端为 InternalDelegationBackend，目标 Role 为 DebugTargetRole。
/// 使用通用汇报（Failure/Impossible/CapabilityGap + 默认 Success），无专有汇报。
/// 框架注册表（BuiltInDefinitions）中注册，测试可直接取用。
/// </summary>
public static class DebugInternalDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "DebugInternalDelegation",
        Name = "调试内部委托",
        Description = "验证内部委托完整流程的调试委托类型",
        DelegationCategory = DelegationCategory.Delivery,
        BackendDefinitionId = "InternalDelegationBackend",
        BackendConfigJson = JsonSerializer.SerializeToNode(
            new InternalDelegationBackendConfig("DebugTargetRole"), DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string>(),
        FormType = typeof(DebugInternalDelegationForm),
        WorkflowPrompt = null,
    };
}

/// <summary>调试内部委托表单。</summary>
public class DebugInternalDelegationForm
{
    [Description("调试任务描述")]
    public string Task { get; set; } = "";
}
