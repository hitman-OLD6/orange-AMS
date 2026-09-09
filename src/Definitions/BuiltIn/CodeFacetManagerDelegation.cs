using System.ComponentModel;

namespace Orange.Ams;

/// <summary>
/// 代码功能管理者委托表单——主 agent 间委托的消息契约（委托方向代码功能管理者主 agent 投递功能面需求）。
/// FacetDescription 描述功能面，供委托方识别与判定复用/新建/拆分。
/// </summary>
public class CodeFacetManagerForm
{
    [Description("功能面描述：该功能面是什么（如「用户认证」「订单系统」）。用于归档索引，规划者据此判定复用/新建/拆分")]
    public string FacetDescription { get; set; } = "";
    [Description("功能面需求：本次要做的功能面需求")]
    public string Task { get; set; } = "";
    [Description("具体需求列表")]
    public List<string>? Requirements { get; set; }
    [Description("验收标准")]
    public string AcceptanceCriteria { get; set; } = "";
}

/// <summary>
/// 代码功能管理者委托——主 agent 间委托的消息契约（2026-08-24 常规 AT 化）：委托方向代码功能管理者主 agent
/// 投递功能面需求，委托类型与目标角色解耦（R6）。主通道投递经 SubmitDelegation 目标参数（三态寻址）
/// 走 MainAgentDelegationService；BackendDefinitionId 指向 SubAgentBackend 仅作子通道兜底 + 资产校验。
/// </summary>
public static class CodeFacetManagerDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "CodeFacetManager",
        Name = "代码功能管理者委托",
        Description = "向代码功能管理者移交功能面需求。管理者维护功能面文档，拆分步骤委托执行者（代码分析/实现/搜索），完成后汇报功能面成果。",
        DelegationCategory = DelegationCategory.Delivery,
        // 2026-08-24 主 agent 间委托重构：CodeFacetManager 转为"主 agent 间委托的消息契约"（表单 + 汇报 schema + 工作流程）。
        // 主通道投递经 SubmitDelegation 目标参数（三态寻址）走 MainAgentDelegationService，不解析 BackendDefinitionId；
        // 此处指向 SubAgentBackend 仅作"子通道兜底"（无目标参数时退化创建子 agent）+ 保证资产校验后端已注册。
        BackendDefinitionId = "SubAgentBackend",
        BackendConfigJson = null,
        ReportDefinitionIds = new List<string> { "CodeFacetManagerReport" },
        FormType = typeof(CodeFacetManagerForm),
        WorkflowPrompt = """
            ## 代码功能管理者工作流程
            1. 读功能面文档了解现状（WriteFile 维护的 .md 文档，若不存在则新建）
            2. 拆分功能面需求为可委托的执行步骤
            3. 逐个委托执行者：需要了解代码先 CodeSearch/CodeAnalysis，实现任务 CodeImplementation
            4. 验收执行者汇报，必要时 LoadAgentArchive 读档重试
            5. 更新功能面文档（记录委托成果与遗留问题）
            6. SubmitReport 向规划者汇报功能面任务成果（多委托时指定 delegationId）
            """,
    };
}
