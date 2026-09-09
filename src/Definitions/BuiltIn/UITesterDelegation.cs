using System.ComponentModel;
using System.Text.Json;

namespace Orange.Ams;

// ═══════════════════════════════════════════════════════════
//  UI 测试员委托--Pattern 3 专用委托示例
//  后端 McpEnhancedBackend，config 硬编码 MCP Server ID（screen-ops-mcp-server）
// ═══════════════════════════════════════════════════════════

/// <summary>UI 测试委托表单。</summary>
public class UITesterForm
{
    [Description("委托目标，单一明确")]
    public string Goal { get; set; } = "";
    [Description("背景信息")]
    public string? Context { get; set; }
    [Description("要测试的应用描述（如何启动、是什么应用）")]
    public string? AppDescription { get; set; }
    [Description("约束条件")]
    public List<string>? Constraints { get; set; }
    [Description("期望的交付物")]
    public string Deliverable { get; set; } = "";
    [Description("测试要点列表")]
    public List<string>? Requirements { get; set; }
}

/// <summary>UI 测试结果汇报表单。</summary>
public class UITestResultForm
{
    [Description("完成状态（success/failed）")]
    public string Status { get; set; } = "";
    [Description("测试摘要")]
    public string Summary { get; set; } = "";
    [Description("执行的测试动作列表")]
    public string[]? ActionsTaken { get; set; }
    [Description("发现的问题列表")]
    public string[]? IssuesFound { get; set; }
    [Description("验证方式（截图证据、操作步骤等）")]
    public string? VerificationMethod { get; set; }
}

/// <summary>
/// UI 测试结果汇报--UITester 委托的专属成功汇报类型。
/// </summary>
public static class UITestResultReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "UITestResult",
        Name = "UI 测试结果",
        Description = "UI 测试委托的专属成功汇报",
        FormType = typeof(UITestResultForm),
    };
}

/// <summary>
/// UI 测试员委托--Pattern 3 示例：专用委托通过 config 指定 MCP Server ID。
/// 子 Agent 自动预装 screen-ops-mcp-server，模拟屏幕操作测试应用界面。
/// </summary>
public static class UITesterDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "UITester",
        Name = "UI 测试委托",
        Description = "UI 自动化测试委托：子 Agent 自动预装 screen-ops-mcp-server，通过模拟屏幕操作（点击、输入、拖动等）测试应用界面，截图验证测试结果。",
        DelegationCategory = DelegationCategory.Delivery,
        BackendDefinitionId = "McpEnhancedBackend",
        BackendConfigJson = JsonSerializer.SerializeToNode(new McpEnhancedBackendConfig
        {
            BoundRoleId = "UITesterRole",
            McpServerIds = ["screen-ops-mcp-server"],
        }, DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string> { "UITestResult" },
        FormType = typeof(UITesterForm),
    };
}
