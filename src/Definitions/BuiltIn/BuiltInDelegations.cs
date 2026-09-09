using System.ComponentModel;
using System.Text.Json;

namespace Orange.Ams;

// ═══════════════════════════════════════════════════════════
//  内置委托类型（静态类 + POCO 实例）+ 对应 POCO 表单
//  绑定关系参考 future-guidance.md 委托类型绑定表
// ═══════════════════════════════════════════════════════════

// ── POCO 表单 ──────────────────────────────────────────────

public class GenericDeliveryForm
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
}

public class GenericOperationForm
{
    [Description("实现任务描述")]
    public string Task { get; set; } = "";
    [Description("背景信息")]
    public string? Context { get; set; }
    [Description("约束条件")]
    public List<string>? Constraints { get; set; }
    [Description("验收标准")]
    public string AcceptanceCriteria { get; set; } = "";
    [Description("操作需求列表")]
    public List<string>? Requirements { get; set; }
}

public class CodeAnalysisForm
{
    [Description("研究目标")]
    public string ResearchGoal { get; set; } = "";
    [Description("研究范围（目录/模块/功能域）")]
    public string? Scope { get; set; }
    [Description("重点关注领域")]
    public List<string>? FocusAreas { get; set; }
    [Description("需要回答的具体问题")]
    public List<string>? Questions { get; set; }
}

public class CodeImplementationForm
{
    [Description("实现任务描述")]
    public string Task { get; set; } = "";
    [Description("预期修改的文件")]
    public List<string>? FilesToModify { get; set; }
    [Description("具体需求")]
    public List<string>? Requirements { get; set; }
    [Description("验收标准")]
    public string AcceptanceCriteria { get; set; } = "";
    [Description("任务颗粒度级别（file/class/method）。指定本委托的主决策层级，grill 将从该层级开始提问。缺省时 grill 无级别约束")]
    public string? GranularityLevel { get; set; }
}

public class DirectoryOperationForm
{
    [Description("操作描述")]
    public string Operation { get; set; } = "";
    [Description("目标路径")]
    public List<string>? TargetPaths { get; set; }
    [Description("具体要求")]
    public List<string>? Requirements { get; set; }
    [Description("验收标准")]
    public string AcceptanceCriteria { get; set; } = "";
}

public class WebResearchForm
{
    [Description("研究主题")]
    public string ResearchTopic { get; set; } = "";
    [Description("需要回答的问题")]
    public List<string>? Questions { get; set; }
    [Description("研究深度")]
    public WebResearchDepth? Depth { get; set; }
}

/// <summary>联网研究深度枚举。</summary>
public enum WebResearchDepth
{
    Overview,
    Detailed,
    Exhaustive,
}

// ── 委托类型定义 ────────────────────────────────────────────

/// <summary>
/// 通用交付委托--描述"要什么"，绑定 GeneralBusinessRole。
/// 通用兜底委托类型，在没有专业委托适配时使用。
/// </summary>
public static class GenericDeliveryDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "GenericDelivery",
        Name = "通用交付委托",
        Description = "描述「要什么」的通用交付委托。适用于没有专业委托类型适配的通用任务。",
        DelegationCategory = DelegationCategory.Delivery,
        BackendConfigJson = JsonSerializer.SerializeToNode(new SubAgentBackendConfig { BoundRoleId = "GeneralBusinessRole" }, DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string> { "GenericDeliveryResult" },
        FormType = typeof(GenericDeliveryForm),
    };
}

/// <summary>
/// 通用操作委托--描述"要怎么做"，绑定 GeneralBusinessRole。
/// 通用兜底委托类型，在没有专业委托适配时使用。
/// </summary>
public static class GenericOperationDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "GenericOperation",
        Name = "通用操作委托",
        Description = "描述「要怎么做」的通用操作委托。适用于没有专业委托类型适配的操作任务。",
        DelegationCategory = DelegationCategory.Operation,
        BackendConfigJson = JsonSerializer.SerializeToNode(new SubAgentBackendConfig { BoundRoleId = "GeneralBusinessRole" }, DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string> { "GenericOperationResult" },
        FormType = typeof(GenericOperationForm),
    };
}
