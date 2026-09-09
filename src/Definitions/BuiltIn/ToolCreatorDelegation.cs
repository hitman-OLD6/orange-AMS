using System.ComponentModel;
using System.Text.Json;

namespace Orange.Ams;

// ═══════════════════════════════════════════════════════════
//  工具创建委托--元工具生成（R5/R6/R7）
//  后端 SubAgentBackend，绑定 ToolCreatorRole（唯一可生成工具的角色）
// ═══════════════════════════════════════════════════════════

/// <summary>工具创建委托表单。</summary>
public class ToolCreatorForm
{
    [Description("要工具化的任务描述")]
    public string Task { get; set; } = "";
    [Description("数据范围/数据特征（数据量级、格式、来源/位置）")]
    public string? DataScope { get; set; }
    [Description("需求细则列表")]
    public List<string>? Requirements { get; set; }
    [Description("验收标准（工具必须通过加载校验 + 批量处理结果正确）")]
    public string? AcceptanceCriteria { get; set; }
    [Description("工具包 ID（如委托已指定工具包，否则由创建者生成）")]
    public string? PackageId { get; set; }
}

/// <summary>工具创建结果汇报表单。</summary>
public class ToolCreatorResultReportForm
{
    [Description("完成状态（success/failed）")]
    public string Status { get; set; } = "";
    [Description("执行摘要：做了什么、产出什么")]
    public string Summary { get; set; } = "";
    [Description("工具包 ID（CreateTool 创建成功后返回）")]
    public string? PackageId { get; set; }
    [Description("工具 ID（PackageId 下唯一）")]
    public string? ToolId { get; set; }
    [Description("验证方式：如何验证批量处理结果")]
    public string? VerificationMethod { get; set; }
}

/// <summary>
/// 工具创建结果汇报--ToolCreator 委托的专属成功汇报类型。
/// </summary>
public static class ToolCreatorResultReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "ToolCreatorResult",
        Name = "工具创建结果",
        Description = "工具创建委托的专属成功汇报，包含工具包 ID 与验证方式",
        FormType = typeof(ToolCreatorResultReportForm),
    };
}

/// <summary>
/// 工具创建委托--将批量数据处理/高度流程化任务工具化为 .csx 脚本工具。
/// 绑定 ToolCreatorRole（唯一可生成工具的角色）。
/// </summary>
public static class ToolCreatorDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "ToolCreator",
        Name = "工具创建委托",
        Description = "将批量处理大量数据或高度流程化任务工具化为 .csx 脚本工具，以高性能处理完成工作，处理后回传 packageId 供复用。",
        DelegationCategory = DelegationCategory.Operation,
        BackendConfigJson = JsonSerializer.SerializeToNode(new SubAgentBackendConfig { BoundRoleId = "ToolCreatorRole" }, DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string> { "ToolCreatorResult" },
        FormType = typeof(ToolCreatorForm),
        WorkflowPrompt = """
            ## 工具创建工作流程
            1. 需求分析：理解 Task/DataScope/Requirements/AcceptanceCriteria，判断是否工具化（批量处理/高度流程化 → 工具化）
            2. 设计：规划 .csx 工具的输入参数、处理逻辑、返回结果
            3. 正式开发：调用 dev-guide_GetToolDevGuide 获取规范，用 package_CreateTool 创建（编译校验通过）
            4. 用 package_LoadToolPackage(packageId) 加载
            5. 调用生成的工具完成批量处理；发现问题用 WriteFile/ReplaceInFile 编辑 .csx 后重载
            6. 完成处理。
            7. 调用 SubmitReport("ToolCreatorResult", {...}) 回传 summary/packageId/toolId/verificationMethod
            """,
    };
}
