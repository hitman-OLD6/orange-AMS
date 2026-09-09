using System.ComponentModel;

namespace Orange.Ams;

// ═══════════════════════════════════════════════════════════
//  4 种通用汇报 + 8 种领域专属汇报（共 12 种）+ 对应 POCO 表单
//  静态类 + POCO 实例。通用汇报（CommonReportTypeIds）所有委托类型自动可用。
//  专属汇报由对应 DelegationDefinition.ReportDefinitionIds[] 声明。
// ═══════════════════════════════════════════════════════════

// ═══════════════════════════════════
//  通用汇报 POCO 表单
// ═══════════════════════════════════

public class SuccessReportForm
{
    [Description("交付内容或成果描述")]
    public string Result { get; set; } = "";
    [Description("执行摘要")]
    public string Summary { get; set; } = "";
}

public class FailureReportForm
{
    [Description("错误描述")]
    public string? Error { get; set; }
    [Description("已尝试的方案及结果")]
    public List<AttemptedSolution>? AttemptedSolutions { get; set; }
    [Description("阻碍完成的问题")]
    public string? Blocker { get; set; }
    [Description("建议委托者下一步做什么")]
    public string? NextSuggestedStep { get; set; }
    [Description("执行摘要")]
    public string Summary { get; set; } = "";
}

public class AttemptedSolution
{
    [Description("方案描述")]
    public string Approach { get; set; } = "";
    [Description("结果或失败原因")]
    public string? Result { get; set; }
}

public class ImpossibleReportForm
{
    [Description("不可行的原因")]
    public string Reason { get; set; } = "";
    [Description("支撑证据")]
    public string? Evidence { get; set; }
    [Description("建议的替代方案")]
    public string? Alternatives { get; set; }
    [Description("执行摘要")]
    public string Summary { get; set; } = "";
}

public class CapabilityGapReportForm
{
    [Description("能力缺口的具体描述：缺什么能力、为什么现有工具/能力无法完成")]
    public string Gap { get; set; } = "";
    [Description("任务描述：要完成的批量处理或流程化任务（供开发合适工具的依据）")]
    public string? TaskDescription { get; set; }
    [Description("数据特征：数据量级、格式、来源/位置（评估工具化方案与性能需求）")]
    public string? DataCharacteristics { get; set; }
    [Description("期望的工具行为：输入 → 处理 → 输出的具体说明")]
    public string? ExpectedBehavior { get; set; }
    [Description("已尝试的方案及结果")]
    public List<AttemptedSolution>? AttemptedSolutions { get; set; }
    [Description("当前具备的能力")]
    public string? AvailableCapabilities { get; set; }
    [Description("建议的工具化方向（可选）：适合生成什么样的 .csx 工具")]
    public string? ToolSuggestion { get; set; }
    [Description("执行摘要")]
    public string Summary { get; set; } = "";
}

// ═══════════════════════════════════
//  领域专属汇报 POCO 表单（交付型）
// ═══════════════════════════════════

public class GenericDeliveryResultForm
{
    [Description("一句话简短描述执行结果")]
    public string Summary { get; set; } = "";
    [Description("详细说明：执行过程、关键决策、遇到的问题等")]
    public string? Detail { get; set; }
    [Description("委托要求的交付产物或产物引用：JSON 值或字符串")]
    public string Payload { get; set; } = "";
    [Description("验证方式说明：客观描述如何验证/验收")]
    public string? VerificationMethod { get; set; }
}

public class CodeAnalysisResultForm
{
    [Description("总览摘要：概括关键发现和结论")]
    public string Summary { get; set; } = "";
    [Description("源码引用列表：每项包含文件路径、行号范围、关键源码摘录和该摘录说明")]
    public string SourceReferences { get; set; } = "";
    [Description("分析说明：结构、流程、关系、风险、未确认点等")]
    public string? Analysis { get; set; }
    [Description("可复用的结构化发现：相关文件列表、符号列表、调用链摘要等")]
    public string? Payload { get; set; }
    [Description("如何验证本次研究结论：搜索方式、阅读范围、交叉检查方法等")]
    public string? VerificationMethod { get; set; }
}

public class WebResearchResultForm
{
    [Description("联网搜索和分析摘要")]
    public string Summary { get; set; } = "";
    [Description("实际使用的查询词、检索路径、筛选策略和覆盖范围")]
    public string? SearchStrategy { get; set; }
    [Description("来源列表：每项包含标题、URL、可信度说明和支持的关键结论")]
    public string Sources { get; set; } = "";
    [Description("综合分析：关键发现、比较、判断依据、适用条件等")]
    public string? Analysis { get; set; }
    [Description("不确定性和时效性说明：冲突信息、缺失信息、可能过期内容等")]
    public string? Uncertainties { get; set; }
    [Description("可复用的结构化结论、链接表或后续行动建议")]
    public string? Payload { get; set; }
    [Description("如何验证搜索质量：来源交叉验证、时间范围检查等")]
    public string? VerificationMethod { get; set; }
}

// ═══════════════════════════════════
//  领域专属汇报 POCO 表单（操作型）
// ═══════════════════════════════════

public class GenericOperationResultForm
{
    [Description("一句话简短描述执行结果")]
    public string Summary { get; set; } = "";
    [Description("详细说明：执行过程、关键决策、遇到的问题等")]
    public string? Detail { get; set; }
    [Description("委托要求的交付信息：JSON 值或字符串")]
    public string? Payload { get; set; }
    [Description("客观描述你是如何验证的：验证步骤、检查项、使用的工具/方法。只描述验证方式，不给出验证结论。最终验收由委托者负责。")]
    public string VerificationMethod { get; set; } = "";
}

public class CodeImplementationResultForm
{
    [Description("一句话描述实现结果")]
    public string Summary { get; set; } = "";
    [Description("变更清单：每项包含文件路径、变更类型和变更摘要")]
    public string ChangedFiles { get; set; } = "";
    [Description("关键实现说明：接口、逻辑、规范遵循情况、重要取舍等")]
    public string? ImplementationNotes { get; set; }
    [Description("辅助信息：新增类型/方法列表、迁移提示。不以完整代码文本为主要产物")]
    public string? Payload { get; set; }
    [Description("客观描述你是如何验证的：测试/编译/检查步骤。只描述验证方式，不给出委托者最终验收结论。")]
    public string VerificationMethod { get; set; } = "";
}

public class DirectoryOperationResultForm
{
    [Description("一句话描述目录操作结果")]
    public string Summary { get; set; } = "";
    [Description("目录变更清单：每项包含路径、操作类型、结果和说明")]
    public string DirectoryChanges { get; set; } = "";
    [Description("关键结果路径列表：新建/移动/生成/保留的核心目录或文件")]
    public string? ResultPaths { get; set; }
    [Description("辅助信息：最终目录结构摘要、未处理项、后续建议等")]
    public string? Payload { get; set; }
    [Description("客观描述目录结果的检查方式：检查的路径、文件数量、结构规则等")]
    public string VerificationMethod { get; set; } = "";
}

// ═══════════════════════════════════════════════════════════
//  通用汇报定义（常驻，所有委托类型自动可用）
// ═══════════════════════════════════════════════════════════

/// <summary>
/// 成功完成汇报--委托目标已达成。
/// </summary>
public static class SuccessReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "Success",
        Name = "成功完成",
        Description = "委托目标已成功达成。",
        FormType = typeof(SuccessReportForm),
    };
}

/// <summary>
/// 执行失败汇报--委托执行过程中发生错误。
/// </summary>
public static class FailureReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "Failure",
        Name = "执行失败",
        Description = "委托执行过程中发生错误，无法完成。",
        FormType = typeof(FailureReportForm),
    };
}

/// <summary>
/// 委托不可行汇报--委托目标在当前环境下无法实现。
/// </summary>
public static class ImpossibleReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "Impossible",
        Name = "委托不可行",
        Description = "委托目标在当前环境下无法实现。",
        FormType = typeof(ImpossibleReportForm),
    };
}

/// <summary>
/// 能力缺口汇报--当前 Role 无法完成委托。
/// </summary>
public static class CapabilityGapReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "CapabilityGap",
        Name = "能力缺口",
        Description = "当前 Role 的能力不足以完成此委托。",
        FormType = typeof(CapabilityGapReportForm),
    };
}

// ═══════════════════════════════════════════════════════════
//  领域专属汇报定义（交付型：必须交付产物或产物引用）
// ═══════════════════════════════════════════════════════════

/// <summary>
/// 通用交付汇报--GenericDelivery 委托的专属成功汇报。
/// 交付型：必须包含 payload（产物或产物引用）。
/// </summary>
public static class GenericDeliveryReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "GenericDeliveryResult",
        Name = "通用交付结果",
        Description = "通用交付委托的专属成功汇报，必须包含交付产物。",
        FormType = typeof(GenericDeliveryResultForm),
    };
}

/// <summary>
/// 代码研究汇报--CodeAnalysis 委托的专属成功汇报。
/// 交付型：必须包含 source_references（源码引用）。
/// </summary>
public static class CodeAnalysisReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "CodeAnalysisResult",
        Name = "代码研究结果",
        Description = "代码研究委托的专属成功汇报，必须包含源码引用和分析。",
        FormType = typeof(CodeAnalysisResultForm),
    };
}

/// <summary>
/// 联网研究汇报--WebResearch 委托的专属成功汇报。
/// 交付型：必须包含 sources（来源列表）。
/// </summary>
public static class WebResearchReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "WebResearchResult",
        Name = "联网研究结果",
        Description = "联网研究委托的专属成功汇报，必须包含搜索来源和分析。",
        FormType = typeof(WebResearchResultForm),
    };
}

// ═══════════════════════════════════════════════════════════
//  领域专属汇报定义（操作型：必须说明验收方式）
// ═══════════════════════════════════════════════════════════

/// <summary>
/// 通用操作汇报--GenericOperation 委托的专属成功汇报。
/// 操作型：必须包含 verification_method（验收方式）。
/// </summary>
public static class GenericOperationReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "GenericOperationResult",
        Name = "通用操作结果",
        Description = "通用操作委托的专属成功汇报，必须包含验收方式。",
        FormType = typeof(GenericOperationResultForm),
    };
}

/// <summary>
/// 代码实现汇报--CodeImplementation 委托的专属成功汇报。
/// 操作型：必须包含 changed_files（变更清单）和 verification_method（验收方式）。
/// </summary>
public static class CodeImplementationReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "CodeImplementationResult",
        Name = "代码实现结果",
        Description = "代码实现委托的专属成功汇报，必须包含变更清单和验证方式。",
        FormType = typeof(CodeImplementationResultForm),
    };
}

/// <summary>
/// 目录操作汇报--DirectoryOperation 委托的专属成功汇报。
/// 操作型：必须包含 directory_changes（目录变更清单）和 verification_method（验收方式）。
/// </summary>
public static class DirectoryOperationReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "DirectoryOperationResult",
        Name = "目录操作结果",
        Description = "目录操作委托的专属成功汇报，必须包含目录变更清单和验证方式。",
        FormType = typeof(DirectoryOperationResultForm),
    };
}

// ── CodeSearch 汇报（新增）──────────────────────────────────

public class CodeSearchResultForm
{
    [Description("发现摘要：概括搜索结果和关键发现")]
    public string Summary { get; set; } = "";
    [Description("文件列表：每项包含文件路径和该文件的简要说明")]
    public string FileList { get; set; } = "";
    [Description("搜索方式说明：使用的搜索条件、浏览的目录范围等")]
    public string? SearchStrategy { get; set; }
}

/// <summary>
/// 代码搜索汇报--CodeSearch 委托的专属成功汇报。
/// 交付型：必须包含 file_list（文件列表+简要说明）。
/// </summary>
public static class CodeSearchReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "CodeSearchResult",
        Name = "代码搜索结果",
        Description = "代码搜索委托的专属成功汇报，必须包含文件列表和各文件简要说明。",
        FormType = typeof(CodeSearchResultForm),
    };
}

// ── WebSummary 汇报（新增）──────────────────────────────────

public class WebSummaryResultForm
{
    [Description("网页 URL")]
    public string Url { get; set; } = "";
    [Description("网页标题")]
    public string? Title { get; set; }
    [Description("总结摘要：一句话概括网页核心内容")]
    public string Summary { get; set; } = "";
    [Description("关键要点：3-8 条核心要点（事实、数据、结论）")]
    public string KeyPoints { get; set; } = "";
    [Description("不确定信息：页面缺失、可能过期、存在冲突的内容")]
    public string? Uncertainty { get; set; }
}

/// <summary>
/// 网页总结汇报--WebSummary 委托的专属成功汇报。
/// 交付型：必须包含 summary（总结摘要）与 key_points（关键要点）。
/// </summary>
public static class WebSummaryReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "WebSummaryResult",
        Name = "网页总结结果",
        Description = "网页总结委托的专属成功汇报，必须包含总结摘要和关键要点。",
        FormType = typeof(WebSummaryResultForm),
    };
}

// ── 代码功能管理者汇报（责任模型重构 2026-08-21）────────────────

public class CodeFacetManagerReportForm
{
    [Description("完成状态：success（成功）/ partial（部分完成）/ failure（失败）")]
    public string Status { get; set; } = "";
    [Description("功能面任务成果摘要")]
    public string Summary { get; set; } = "";
    [Description("涉及文件列表：本次功能面任务修改/新增/分析的文件")]
    public string? Files { get; set; }
    [Description("遗留问题：未完成项、后续建议")]
    public string? RemainingIssues { get; set; }
}

/// <summary>
/// 代码功能管理者汇报--CodeFacetManager 委托的专属成功汇报。
/// 交付型：必须包含 status（完成状态）与 summary（成果摘要）。
/// </summary>
public static class CodeFacetManagerReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "CodeFacetManagerReport",
        Name = "代码功能管理者结果",
        Description = "代码功能管理者委托的专属成功汇报，必须包含完成状态和功能面任务成果摘要。",
        FormType = typeof(CodeFacetManagerReportForm),
    };
}
