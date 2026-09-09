using System.ComponentModel;
using System.Text.Json;

namespace Orange.Ams.Definitions.BuiltIn;

// ═══════════════════════════════════════════════════════════
//  Godot 操作者委托--Pattern 3 专用委托示例
//  后端 McpEnhancedBackend，config 硬编码 MCP Server ID（godot-mcp-server）
// ═══════════════════════════════════════════════════════════

/// <summary>Godot 操作者委托表单。</summary>
public class GodotOperatorForm
{
    [Description("委托目标，单一明确")]
    public string Goal { get; set; } = "";
    [Description("背景信息")]
    public string? Context { get; set; }
    [Description("目标场景文件路径（可选）")]
    public string? ScenePath { get; set; }
    [Description("约束条件")]
    public List<string>? Constraints { get; set; }
    [Description("期望的交付物")]
    public string Deliverable { get; set; } = "";
    [Description("交付物列表")]
    public List<string>? Requirements { get; set; }
}

/// <summary>
/// Godot 操作者委托--Pattern 3 示例：专用委托通过 config 指定 MCP Server ID。
/// 子 Agent 自动预装 godot-mcp-server，操作 Godot 编辑器完成场景搭建等任务。
/// </summary>
public static class GodotOperatorDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "GodotOperator",
        Name = "Godot 操作者委托",
        Description = "Godot 引擎操作委托：子 Agent 自动预装 godot-mcp-server，直接操作 Godot 编辑器完成场景搭建、节点管理、脚本编写等任务。",
        DelegationCategory = DelegationCategory.Delivery,
        BackendDefinitionId = "McpEnhancedBackend",
        BackendConfigJson = JsonSerializer.SerializeToNode(new McpEnhancedBackendConfig
        {
            BoundRoleId = "GodotOperatorRole",
            McpServerIds = ["godot-mcp-server"],
        }, DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string> { "GenericOperationResult" },
        FormType = typeof(GodotOperatorForm),
    };
}
