using System.ComponentModel;
using System.Text.Json;

namespace Orange.Ams.Definitions.BuiltIn;

// ═══════════════════════════════════════════════════════════
//  有助手参与的通用委托（AssistedDelivery）
//  Pattern 2: 表单含 DelegationJson 数组字段（委托 JSON 列表）→ 后端创建前从 DelegationJson 预装 MCP
//  FormType 反射用（SchemaNotationRenderer）
// ═══════════════════════════════════════════════════════════

/// <summary>MCP 连接请求表单字段（DelegationJson 数组元素）。</summary>
public class McpConnectionRequest
{
    [Description("MCP Server 配置的 JSON 字符串")]
    public string? ConfigJson { get; set; }
    [Description("按名选择已注册的 MCP Server")]
    public string? ServerId { get; set; }
    [Description("要预装的 Skill ID 列表（可选）")]
    public string[]? SkillIds { get; set; }
}

/// <summary>有助手参与的通用委托表单。</summary>
public class AssistedDeliveryForm
{
    [Description("委托目标，单一明确")]
    public string Goal { get; set; } = "";
    [Description("背景信息")]
    public string? Context { get; set; }
    [Description("约束条件")]
    public List<string>? Constraints { get; set; }
    [Description("期望的交付物")]
    public string Deliverable { get; set; } = "";
    [Description("交付物列表")]
    public List<string>? Requirements { get; set; }
    [Description("MCP 连接请求列表（可选）：每个元素描述一个要预装的 MCP Server")]
    public List<McpConnectionRequest>? DelegationJson { get; set; }
}

/// <summary>
/// 有助手参与的通用委托--Pattern 2 示例委托类型。
/// 表单含 DelegationJson 数组字段（MCP 连接请求列表），后端创建前从表单解析并预装 MCP。
/// </summary>
public static class AssistedDeliveryDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "AssistedDelivery",
        Name = "有助手参与的通用委托",
        Description = "带 MCP 助手参与模式的通用委托：发起时指定需要预装的 MCP Server，子 Agent 自动获得助手能力。",
        DelegationCategory = DelegationCategory.Delivery,
        BackendDefinitionId = "McpEnhancedBackend",
        BackendConfigJson = JsonSerializer.SerializeToNode(new McpEnhancedBackendConfig { BoundRoleId = "GeneralBusinessRole" }, DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string> { "GenericDeliveryResult" },
        FormType = typeof(AssistedDeliveryForm),
    };
}
