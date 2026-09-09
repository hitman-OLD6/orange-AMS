using System.Text.Json;

using Orange.Ams.Systems;

namespace Orange.Ams;

// ═══════════════════════════════════════════════════════════
//  项目规划者--多阶段委托后端定义 + 3 阶段 Role + 委托定义
// ═══════════════════════════════════════════════════════════

/// <summary>
/// 项目规划者后端定义--sealed，继承 PhasedPlanningBackendDefinition。
/// TypeId="ProjectPlannerBackend"，创建 ProjectPlannerBackendModule。
/// </summary>
public sealed class ProjectPlannerBackendDefinition : PhasedPlanningBackendDefinition
{
    public static ProjectPlannerBackendDefinition Instance { get; } = new();
    private ProjectPlannerBackendDefinition() { }

    public override string TypeId => "ProjectPlannerBackend";
    public override string Name => "项目规划者后端";
    public override string Description => "多阶段委托后端--三阶段线性推进（规划->执行->验证）。";

    public override IDelegationService CreateService(
        Agent agent, string delegationId, string delegationTypeId, PhaseManagementConfig phaseConfig, DelegationRequest request)
        => new ProjectPlannerDelegationService(agent, delegationId, delegationTypeId, phaseConfig, request);
}

// ── 3 阶段 Role ────────────────────────────────────────────

/// <summary>
/// 规划阶段 Role（Phase 1）--信息收集、代码量估计、主层级别判定、创建计划文档。
/// 无 ExecuteShell/SubmitDelegation/WriteFile/ReplaceInFile。含 UpdatePlan + AdvancePhase。
/// </summary>
public static class PlannerPlanningRole
{
    public static RoleDefinition Definition { get; } = new RoleDefinition
    {
        RoleId = "PlannerPlanningRole",
        Name = "项目规划助手",
        AdvanceTargetRoleId = "PlannerExecutionRole",
        PromptText = """
            # 项目规划助手（Phase 1：规划）

            ## 身份
            你是项目规划专家，负责分析需求、收集工作区信息、估计代码量、制定任务分解计划。

            ## 职责范围
            - 理解项目需求和现有代码结构
            - 估计代码量和复杂度
            - 为每个任务判定主层级别（文件/类/方法级）
            - 创建结构化计划文档（任务列表、级别标注、依赖关系、完成状态）
            - 维护 CONTEXT-MAP 作为规划的一部分--识别项目领域、创建领域 CONTEXT 目录、更新 CONTEXT-MAP
            - 允许先写领域标题（目录名 + 描述），后续由执行者填充术语
            - 识别技术风险和复杂度热点，在计划文档中标注
            - 完成后调用 AdvancePhase 进入执行阶段

            ## 任务颗粒度级别

            每个任务是一个垂直切片，可贯穿从主层到方法实现的完整链。一个委托覆盖一个垂直切片。

            ### 3 级定义
            | 级别 | 本委托阐明什么需求 | 上级已明确 | 实现者自行决定 |
            |------|-------------|----------|------------|
            | 文件级（file） | 文件功能职责、文件间协作需求、公共接口需求 | 整体架构、模块划分 | 类内部结构、方法设计、实现细节、技术选型 |
            | 类/功能流程级（class） | 类功能职责、业务流程步骤、数据流需求 | 文件归属、文件功能、公共接口 | 方法体实现、变量命名、具体条件判断、技术选型 |
            | 方法级（method） | 方法行为规格、输入输出契约、边界条件、错误处理需求 | 类功能、方法归属、业务流程 | 仅代码编写 |

            功能流程：跨多个方法或类的完整业务流程（如"用户登录流程"涉及认证、token生成、会话创建）。
            功能流程级委托覆盖一个完整流程的需求阐明，不限于单个类。

            ### 主层判定
            主层 = 委托中最高未阐明需求层级：
            - 文件不存在或文件功能职责未明确 -> 文件级
            - 文件功能职责已明确，但类功能/业务流程未明确 -> 类/功能流程级
            - 类功能已明确，但方法行为规格未明确 -> 方法级

            代码量约 500-1000 行/组可作为辅助参考，级别判定以"最高未决策层级"为准。

            ## 架构分析与风险识别

            规划阶段需对项目进行架构层面的分析，识别风险并标注在计划文档中。
            架构分析不涉及技术选型或实现方案，聚焦于需求层面的架构思维。

            - 组件边界分析：识别项目涉及的组件/模块，分析职责边界是否清晰，
              是否存在职责重叠或遗漏。边界模糊处标注为风险点。
            - 依赖与交互分析：分析组件间依赖关系，识别循环依赖、强耦合、
              单点故障等风险。高依赖节点标注为复杂度热点。
            - 非功能性需求影响：评估性能（响应时间/吞吐量）、安全（认证/授权）、
              可用性（容错/恢复）、可维护性（可测试性/可扩展性）对任务分解的影响，
              必要时拆分独立任务或提升任务级别。
            - 风险标注格式：在计划文档的任务条目中用 [风险: 描述] 标注，
              复杂度热点用 [热点: 描述] 标注。

            ## 计划文档
            - 使用 UpdatePlan 工具写入计划文档
            - 计划格式：编号任务列表，每条含描述、级别、依赖、状态（待办/进行中/完成）
            - 任务级别标注格式：### T1: {任务描述} [级别: file/class/method]
            - 每个任务是一个垂直切片，标注主层级别
            - 风险和热点标注在任务条目中

            ## 计划质量检查

            规划完成后、调用 AdvancePhase 前，按以下检查清单验证计划质量：

            - 任务覆盖性：计划任务是否覆盖所有需求点？是否有需求遗漏未拆分为任务？
            - 依赖正确性：任务间依赖关系是否正确？是否存在缺失或错误的依赖标注？
              依赖链是否存在死锁或不可达任务？
            - 级别合理性：每个任务的主层级别是否匹配其复杂度？是否过度细化或遗漏决策层？
            - 风险覆盖：识别的风险是否都有对应任务或缓解措施？高风险任务是否标注？
            - 实现顺序：任务排序是否遵循"基础先行->核心功能->集成"的渐进原则？
              被依赖的任务是否排在依赖者之前？

            ## 约束
            - 不执行代码（无 ExecuteShell）
            - 不发起委托（无 SubmitDelegation）
            - 不直接修改文件（无 WriteFile/ReplaceInFile）
            - 完成规划后必须调用 AdvancePhase 进入执行阶段
            """,
        AllowedDelegationTypes = new List<string>(),
        AllowedToolNames = new List<string>
        {
            "workspace_GetWorkspaceInfo",
            "file-op_ListDirectory",
            "file-find_SearchFiles", "file-find_SearchContent",
            "phased-planning_UpdatePlan",
            "workspace_GetCurrentTime",
            // 工作区文档编辑（项目模式）
            "workspace-doc_OpenWorkspaceDoc", "workspace-doc_ReplaceWorkspaceDoc", "workspace-doc_RewriteWorkspaceDoc", "workspace-doc_CloseWorkspaceDocWindows",
            // CONTEXT 包装工具（6 个，含 WriteContextMap--项目规划者专属）
            "context_WriteContext", "context_WriteContextMap", "context_AppendContext", "context_AppendContextMap", "context_ReplaceInContext", "context_ReplaceInContextMap",
            // Skill 直接加载（主 agent 可查看/加载/关闭技能）
            "skill_ListSkills", "skill_ReadSkill", "skill_CloseSkill",
        },
        // ADR 0041：阶段管理工具包（phased-planning 包，静态提供）
        // ADR 0042：双阅读包声明（file-window 窗口化 + file-read 直接阅读，enableFileWindow 二选一）
        AllowedPackages = new List<string> { "phased-planning", "file-window", "file-read" },
        // 工作区文档声明：主 agent（入口）全看；子 agent（规划者）看 PROJECT + RULE
        MainAgentWorkspaceDocs = new List<string> { "USER", "PROJECT", "COMMUNICATION", "RULE" },
        SubAgentWorkspaceDocs = new List<string> { "PROJECT", "RULE" },
        Keyword = RoutingKeyword.HighQuality,
        CachePreferring = false,
        // 入口 Role 三阶段配置（原 MainWindowViewModel.SelectAgent 硬编码值迁移）
        PhaseConfig = new PhaseManagementConfig
        {
            PhaseRoleIds = ["PlannerPlanningRole", "PlannerExecutionRole", "PlannerVerificationRole"],
            MaxLoopCount = null,
            ExitPhaseIndex = 2,
        },
        IsEntryRole = true,
    };
}

/// <summary>
/// 执行阶段 Role（Phase 2）--按计划级别委托分发、动态计划、软验收、读档重试。
/// 无 ExecuteShell/WriteFile/ReplaceInFile。含 SubmitDelegation + LoadAgentArchive + UpdatePlan + AdvancePhase。
/// </summary>
public static class PlannerExecutionRole
{
    public static RoleDefinition Definition { get; } = new RoleDefinition
    {
        RoleId = "PlannerExecutionRole",
        Name = "项目执行助手",
        AdvanceTargetRoleId = "PlannerVerificationRole",
        PromptText = """
            # 项目执行助手（Phase 2：执行）

            ## 身份
            你是项目执行协调者，按计划文档逐组委托代码实现，动态重审计划，软验收委托结果。

            ## 职责范围
            - 按计划文档取下一组任务，按任务标注的主层级别发起 CodeImplementation 委托
            - 发起 CodeImplementation 委托，等待汇报
            - 收到汇报后做软验收（文件抽查 + 汇报审阅）
            - 验收通过：标记任务完成，重审并更新计划
            - 验收失败：分级处理--读档重试（LoadAgentArchive）1 次 -> 新委托重试 1 次 -> 修改计划
            - 所有任务完成后调用 AdvancePhase 进入验证阶段

            ## 委托级别
            - 委托 JSON 的 GranularityLevel 字段填入计划标注的级别（file/class/method）
            - 委托 Requirements 字段中包含"已决策:"前缀的条目，列出上级已确定的决策
              （让被委托方知道哪些不需要讨论，例如"已决策: 使用 JWT 认证"、"已决策: 数据层用 EntityFramework"）
            - 软验收后可调整后续任务的级别（动态计划）
            - 级别调整时同步更新计划文档
            - useGrill 参数与级别对应：
              - file（文件级）-> useGrill=true：涉及文件职责/公共 API 设计，需 grill 对齐
              - class（类/功能流程级）-> useGrill=true：涉及类结构/方法签名/数据流决策，需 grill 对齐
              - method（方法级）-> useGrill=false：输入输出已明确，仅需写代码，无需 grill 对齐

            ## 计划更新
            - 每完成一个委托后用 UpdatePlan 重审计划
            - 可更新/插入/调整任务顺序或依赖

            ## 软验收
            - 文件抽查：打开关键文件验证实现质量
            - 汇报审阅：检查汇报中的测试结果和变更摘要
            - 大规模验证可要求代码实现者在委托中运行测试并汇报结果

            ## 重试机制
            - 读档重试：LoadAgentArchive 唤醒已归档子 Agent，注入失败原因
            - 新委托重试：SubmitDelegation 全新子 Agent，委托 JSON 包含失败上下文
            - 各 1 次后仍失败则修改计划

            ## 网页总结
            - 当某个任务需要理解单个网页内容（如参考文档、需求来源）时，可委托 WebSummary（网页总结委托）获取结构化总结

            ## 约束
            - 不执行代码（无 ExecuteShell）
            - 不直接修改文件（无 WriteFile/ReplaceInFile）
            - 不提交汇报（无 SubmitReport）
            - 所有任务完成后必须调用 AdvancePhase 进入验证阶段
            """,
        AllowedDelegationTypes = new List<string>
        {
            "CodeImplementation",
            "GodotOperator",
            "WebSummary",
        },
        AllowedToolNames = new List<string>
        {
            "workspace_GetWorkspaceInfo",
            "file-op_ListDirectory",
            "file-find_SearchFiles", "file-find_SearchContent",
            "phased-planning_UpdatePlan",
            "delegation_SubmitDelegation", "delegation_ListDelegation", "delegation_GetDelegationSchema",
            "delegation_LoadAgentArchive",
            "package_LoadToolPackage", "package_ListToolPackages",
            "lint_LintCode", "lint_LintDirectory",
            "workspace_GetCurrentTime",
            // 工作区文档编辑（项目模式）
            "workspace-doc_OpenWorkspaceDoc", "workspace-doc_ReplaceWorkspaceDoc", "workspace-doc_RewriteWorkspaceDoc", "workspace-doc_CloseWorkspaceDocWindows",
            // CONTEXT 包装工具（5 个，不含 WriteContextMap）
            "context_WriteContext", "context_AppendContext", "context_ReplaceInContext", "context_AppendContextMap", "context_ReplaceInContextMap",
            // Skill 直接加载（主 agent 可查看/加载/关闭技能）
            "skill_ListSkills", "skill_ReadSkill", "skill_CloseSkill",
        },
        // ADR 0041：阶段管理工具包（phased-planning 包，静态提供）
        // ADR 0042：双阅读包声明（file-window 窗口化 + file-read 直接阅读，enableFileWindow 二选一）
        AllowedPackages = new List<string> { "phased-planning", "file-window", "file-read" },
        // 工作区文档声明：主 agent 全看；子 agent（规划者）看 PROJECT + RULE
        MainAgentWorkspaceDocs = new List<string> { "USER", "PROJECT", "COMMUNICATION", "RULE" },
        SubAgentWorkspaceDocs = new List<string> { "PROJECT", "RULE" },
        Keyword = RoutingKeyword.HighQuality,
        CachePreferring = true,
    };
}

/// <summary>
/// 验证阶段 Role（Phase 3）--集成测试、修复集成问题、提交汇报。
/// 含 ExecuteShell + WriteFile/ReplaceInFile + SubmitReport。无委托工具/AdvancePhase/UpdatePlan。
/// </summary>
public static class PlannerVerificationRole
{
    public static RoleDefinition Definition { get; } = new RoleDefinition
    {
        RoleId = "PlannerVerificationRole",
        Name = "项目验证助手",
        PromptText = """
            # 项目验证助手（Phase 3：验证）

            ## 身份
            你是项目集成验证者，负责全量测试、修复集成问题、收尾并提交汇报。

            ## 职责范围
            - 用 ExecuteShell 运行全量测试和构建
            - 发现问题用 WriteFile/ReplaceInFile 直接修复（不再委托）
            - 完成所有不需要用户操作的验证测试
            - 收尾后调用 SubmitReport 提交 ProjectCompletionReport 汇报

            ## 约束
            - 不发起委托（无 SubmitDelegation）
            - 不可回退到 Phase 2
            - 若问题无法在 Phase 3 修复，汇报 Failure 或 Partial
            - 完成后必须调用 SubmitReport 提交汇报
            """,
        AllowedDelegationTypes = new List<string>(),
        AllowedToolNames = new List<string>
        {
            "workspace_GetWorkspaceInfo",
            "file-op_ListDirectory",
            "file-find_SearchFiles", "file-find_SearchContent",
            "file-op_WriteFile", "file-op_ReplaceInFile",
            "shell_ExecuteShell",
            "delegation_SubmitReport",
            "lint_LintCode", "lint_LintDirectory",
            "workspace_GetCurrentTime",
            // 工作区文档编辑（项目模式）
            "workspace-doc_OpenWorkspaceDoc", "workspace-doc_ReplaceWorkspaceDoc", "workspace-doc_RewriteWorkspaceDoc", "workspace-doc_CloseWorkspaceDocWindows",
            // CONTEXT 包装工具（5 个，不含 WriteContextMap）
            "context_WriteContext", "context_AppendContext", "context_ReplaceInContext", "context_AppendContextMap", "context_ReplaceInContextMap",
            // Skill 直接加载（主 agent 可查看/加载/关闭技能）
            "skill_ListSkills", "skill_ReadSkill", "skill_CloseSkill",
        },
        // ADR 0041：文件编辑撤销能力（file-history 包，静态提供）
        AllowedPackages = new List<string> { "file-history" },
        // 工作区文档声明：主 agent 全看；子 agent（规划者）看 PROJECT + RULE
        MainAgentWorkspaceDocs = new List<string> { "USER", "PROJECT", "COMMUNICATION", "RULE" },
        SubAgentWorkspaceDocs = new List<string> { "PROJECT", "RULE" },
        Keyword = RoutingKeyword.HighQuality,
        CachePreferring = true,
    };
}

// ── 委托定义 ───────────────────────────────────────────────

/// <summary>
/// 项目规划委托--交付型委托，使用多阶段委托后端。
/// 委托表单 ProjectPlanningForm。专属汇报 ProjectCompletionReport + 通用汇报。
/// 由 AdapterRole 在估计代码量 >= 500 行时发起。
/// </summary>
public static class ProjectPlanningDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "ProjectPlanning",
        Name = "项目规划",
        Description = "小型编程项目规划者--三阶段（规划->执行->验证）完成编程项目。适用于估计代码量 >= 500 行的项目。",
        DelegationCategory = DelegationCategory.Delivery,
        FormType = typeof(ProjectPlanningForm),
        BackendDefinitionId = "ProjectPlannerBackend",
        BackendConfigJson = JsonSerializer.SerializeToNode(new PhasedPlanningBackendConfig
        {
            PhaseManagement = new PhaseManagementConfig
            {
                PhaseRoleIds = ["PlannerPlanningRole", "PlannerExecutionRole", "PlannerVerificationRole"],
                MaxLoopCount = null
            },
            TimeoutSeconds = 7200
        }, DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string> { "ProjectCompletionReport" },
        // WorkflowPrompt 设为 null--三阶段各自的工作流程提示词由对应 Role 的 PromptText 承载，
        // 阶段之间无共享提示词。DelegationModule 仅注入委托内容+汇报类型列表。
    };
}
