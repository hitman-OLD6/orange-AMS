using Orange.Ams.AiService;
using Orange.Ams.Definitions.BuiltIn;

namespace Orange.Ams;

/// <summary>
/// 内置定义总注册入口（框架默认定义）。
/// 框架初始化时调用 RegisterAll()：注册全部内置 Role/委托/汇报定义 + 已知模态接口。
/// 注册表（RoleDefinitionRegistry/DelegationTypeRegistry/ReportDefinitionRegistry）由
/// 本类统一填充；通用汇报（CommonReportTypeIds）随引擎一起初始化，保持"常驻"语义。
/// </summary>
public static class BuiltInDefinitions
{
    /// <summary>全部内置 Role 定义（框架默认 Role）。</summary>
    public static IReadOnlyList<RoleDefinition> GetAllRoles() => new List<RoleDefinition>
    {
        // 通用角色
        AdapterRole.Definition,
        GeneralBusinessRole.Definition,
        AnswererRole.Definition,
        // 专业角色
        CodeAnalyzerRole.Definition,
        CodeSearcherRole.Definition,
        CodeImplementationRole.Definition,
        DirectoryOperationRole.Definition,
        WebResearchRole.Definition,
        WebSummarizerRole.Definition,
        // grill 角色
        GrillAlignerRole.Definition,
        GrillAnswererRole.Definition,
        GrillReviewerRole.Definition,
        // 主 agent 间委托 grill 角色（验收方 + 受审汇报者，2026-08-24）
        DelegationReviewerRole.Definition,
        GrillDefenderRole.Definition,
        // 内部/调试角色
        ContextManagerRole.Definition,
        DebugTargetRole.Definition,
        DebugOriginRole.Definition,
        // MCP 增强角色
        GodotOperatorRole.Definition,
        UITesterRole.Definition,
        ToolCreatorRole.Definition,
        // 项目规划者角色
        PlannerPlanningRole.Definition,
        PlannerExecutionRole.Definition,
        PlannerVerificationRole.Definition,
        // 测试项目规划者角色
        TestPlannerAnalysisRole.Definition,
        TestPlannerBuildingRole.Definition,
        TestPlannerVerificationRole.Definition,
        // LPP 六阶段角色
        LppDailyRole.Definition,
        LppInfoRole.Definition,
        LppPlanningRole.Definition,
        LppExecutionRole.Definition,
        LppReviewRole.Definition,
        LppAftermathRole.Definition,
        // 代码功能管理者（责任模型重构）
        CodeFacetManagerRole.Definition,
    };

    /// <summary>全部内置委托定义。</summary>
    public static IReadOnlyList<DelegationDefinition> GetAllDelegations() => new List<DelegationDefinition>
    {
        // 通用委托
        GenericDeliveryDelegation.Definition,
        GenericOperationDelegation.Definition,
        // 专业委托
        CodeAnalysisDelegation.Definition,
        CodeSearchDelegation.Definition,
        CodeImplementationDelegation.Definition,
        DirectoryOperationDelegation.Definition,
        WebResearchDelegation.Definition,
        WebSummaryDelegation.Definition,
        // MCP 增强委托
        AssistedDeliveryDelegation.Definition,
        GodotOperatorDelegation.Definition,
        UITesterDelegation.Definition,
        ToolCreatorDelegation.Definition,
        // 多阶段委托
        ProjectPlanningDelegation.Definition,
        TestProjectPlanningDelegation.Definition,
        // 代码功能管理者委托（责任模型重构）
        CodeFacetManagerDelegation.Definition,
        // 内部/调试委托
        ContextMaintenanceDelegation.Definition,
        DebugInternalDelegation.Definition,
    };

    /// <summary>全部内置汇报定义（通用汇报 + 专属汇报）。</summary>
    public static IReadOnlyList<ReportDefinition> GetAllReports() => new List<ReportDefinition>
    {
        // 通用汇报（常驻，CommonReportTypeIds）
        SuccessReportDefinition.Definition,
        FailureReportDefinition.Definition,
        ImpossibleReportDefinition.Definition,
        CapabilityGapReportDefinition.Definition,
        // 交付型专属汇报
        GenericDeliveryReportDefinition.Definition,
        CodeAnalysisReportDefinition.Definition,
        WebResearchReportDefinition.Definition,
        CodeSearchReportDefinition.Definition,
        WebSummaryReportDefinition.Definition,
        // 操作型专属汇报
        GenericOperationReportDefinition.Definition,
        CodeImplementationReportDefinition.Definition,
        DirectoryOperationReportDefinition.Definition,
        // 多阶段专属汇报
        ProjectCompletionReportDefinition.Definition,
        TestProjectCompletionReportDefinition.Definition,
        // MCP 增强专属汇报
        UITestResultReportDefinition.Definition,
        ToolCreatorResultReportDefinition.Definition,
        // 代码功能管理者汇报（责任模型重构）
        CodeFacetManagerReportDefinition.Definition,
        // 内部委托专属汇报
        CompressionResultReport.Definition,
    };

    /// <summary>
    /// 注册全部内置定义 + 已知模态接口 + 引擎机制必需角色。框架初始化（OrangeApp）时调用。
    /// 保持通用汇报"常驻"语义（CommonReportTypeIds 随引擎一起初始化）。
    /// </summary>
    public static void RegisterAll()
    {
        // 模态接口注册（RequiredModalities 字符串化映射）
        ModalityTypeResolver.Register("IVisionCapable", typeof(IVisionCapable));
        ModalityTypeResolver.Register("IAudioCapable", typeof(IAudioCapable));

        foreach (var role in GetAllRoles())
            RoleDefinitionRegistry.Register(role);

        foreach (var delegation in GetAllDelegations())
            DelegationTypeRegistry.Register(delegation);

        foreach (var report in GetAllReports())
            ReportDefinitionRegistry.Register(report);

        // 引擎机制必需角色（不随版本分发，常驻）
        RegisterEngineEssentialRoles();
    }

    /// <summary>
    /// 注册引擎机制必需角色（如提示词反思者 ReflectorRole）——引擎常驻，不随版本/资产包分发，
    /// 在版本定义 ReplaceAll 后需重新注册（对齐通用汇报"常驻"语义）。
    /// </summary>
    public static void RegisterEngineEssentialRoles()
    {
        RoleDefinitionRegistry.Register(ReflectorRole.Definition);
    }
}
