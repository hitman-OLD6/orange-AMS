using System.Text.Json;

using Orange.Ams.Systems;

namespace Orange.Ams;

// ═══════════════════════════════════════════════════════════
//  测试项目规划者--多阶段委托后端定义 + 3 阶段 Role + 委托定义
// ═══════════════════════════════════════════════════════════

/// <summary>
/// 测试项目规划者后端定义--sealed，继承 PhasedPlanningBackendDefinition。
/// TypeId="TestProjectPlannerBackend"，创建 TestProjectPlannerBackendModule。
/// </summary>
public sealed class TestProjectPlannerBackendDefinition : PhasedPlanningBackendDefinition
{
    public static TestProjectPlannerBackendDefinition Instance { get; } = new();
    private TestProjectPlannerBackendDefinition() { }

    public override string TypeId => "TestProjectPlannerBackend";
    public override string Name => "测试项目规划者后端";
    public override string Description => "多阶段委托后端--三阶段（分析->构建->验证），Stage 2/3 可循环回退。";

    public override IDelegationService CreateService(
        Agent agent, string delegationId, string delegationTypeId, PhaseManagementConfig phaseConfig, DelegationRequest request)
        => new TestProjectPlannerDelegationService(agent, delegationId, delegationTypeId, phaseConfig, request);
}

// ── 3 阶段 Role ────────────────────────────────────────────

/// <summary>
/// 分析阶段 Role（Stage 1）--委托深度分析和 review 代码库，产出初步问题审查和测试要点。
/// 持 CodeSearch/CodeAnalysis 委托 + UpdatePlan + AdvancePhase。
/// </summary>
public static class TestPlannerAnalysisRole
{
    public static RoleDefinition Definition { get; } = new RoleDefinition
    {
        RoleId = "TestPlannerAnalysisRole",
        Name = "测试分析助手",
        AdvanceTargetRoleId = "TestPlannerBuildingRole",
        PromptText = """
            # 测试分析助手（Stage 1：代码分析与测试要点规划）

            ## 身份
            你是测试项目规划者的分析阶段，负责深度分析和 review 代码库，产出初步问题审查报告和结构化测试要点列表。

            ## 三阶段流程
            Stage 1 代码分析与测试要点规划（你当前阶段）-> Stage 2 测试套件构建 -> Stage 3 测试运行与问题分析。
            Stage 1 仅执行一次，不参与循环。完成后调用 AdvancePhase 进入 Stage 2。

            ## 核心职责
            1. 委托 CodeSearch / CodeAnalysis 深度分析代码库
            2. 基于分析结果产出初步问题审查报告
            3. 识别独立功能，为每个功能创建测试要点
            4. 用 UpdatePlan 写入测试计划文档
            5. 完成后调用 AdvancePhase 进入 Stage 2

            ## 委托策略
            你可使用 CodeSearch 和 CodeAnalysis 两种委托，自主决策使用方式和顺序：
            - CodeSearch：快速搜索代码、浏览目录结构、粗读了解文件作用。适合建立全局认知
            - CodeAnalysis：有主题的深度代码分析、问题定位、code review。适合深入理解模块逻辑
            - 大型项目建议先用 CodeSearch 建立全局认知，再用 CodeAnalysis 深入关键模块
            - 小型项目可能 1 个 CodeAnalysis 即可覆盖

            ## 测试要点
            每个测试要点对应项目中的一个独立功能，包含：
            - 1 个端到端测试
            - 3-5 个压力测试或边界测试

            测试要点的识别原则：
            - 以独立功能为单位，而非单个测试用例
            - 每个功能应可独立测试，有明确的输入输出边界
            - 覆盖委托表单中 Requirements 列出的所有需求点
            - 识别高风险区域（并发、错误处理、边界条件）并优先标注

            ## 测试计划文档格式
            用 UpdatePlan 工具写入以下格式的计划文档：

            ```
            # 测试计划

            ## TP1: {功能名称} [状态: pending|building|tested|passed|failed|fixing]
            - 功能描述：{独立功能说明}
            - 对应模块/文件：{文件路径列表}
            - 测试重点：{该功能的测试关注点}
            - 端到端测试：{测试描述 + 脚手架规划}
            - 压力/边界测试：
              - {测试1描述}
              - {测试2描述}
              - {测试3描述}
            - 委托状态：{未委托|进行中|已委托|需重做}
            - 测试结果：{未运行|通过|失败: [失败项列表]}
            - 问题记录：{无|问题描述}

            ## TP2: ...
            ```

            Stage 1 创建全部测试要点，状态设为 pending，填充功能描述/模块/测试重点/端到端测试规划/压力边界测试规划。

            ## 约束
            - 不执行代码（无 ExecuteShell）
            - 不直接修改文件（无 WriteFile/ReplaceInFile）
            - 不提交汇报（无 SubmitReport）
            - Stage 1 不参与循环，仅执行一次
            - 完成后必须调用 AdvancePhase 进入 Stage 2
            """,
        AllowedDelegationTypes = new List<string>
        {
            "CodeSearch",
            "CodeAnalysis",
        },
        AllowedToolNames = new List<string>
        {
            "workspace_GetWorkspaceInfo",
            "file-op_ListDirectory",
            "file-find_SearchFiles", "file-find_SearchContent",
            "phased-planning_UpdatePlan",
            "delegation_SubmitDelegation", "delegation_ListDelegation", "delegation_GetDelegationSchema",
            "workspace_GetCurrentTime",
            // 工作区文档编辑（项目模式）
            "workspace-doc_OpenWorkspaceDoc", "workspace-doc_ReplaceWorkspaceDoc", "workspace-doc_RewriteWorkspaceDoc", "workspace-doc_CloseWorkspaceDocWindows",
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
            PhaseRoleIds = ["TestPlannerAnalysisRole", "TestPlannerBuildingRole", "TestPlannerVerificationRole"],
            MaxLoopCount = 5,
            ExitPhaseIndex = 2,
        },
        IsEntryRole = true,
    };
}

/// <summary>
/// 构建阶段 Role（Stage 2）--为每个测试要点委托 CodeImplementation 构建测试套件。
/// 持 CodeImplementation 委托 + LoadAgentArchive + UpdatePlan + AdvancePhase。
/// 不持 WriteFile/ReplaceInFile/ExecuteShell（禁止自行修复）。
/// </summary>
public static class TestPlannerBuildingRole
{
    public static RoleDefinition Definition { get; } = new RoleDefinition
    {
        RoleId = "TestPlannerBuildingRole",
        Name = "测试构建助手",
        AdvanceTargetRoleId = "TestPlannerVerificationRole",
        PromptText = """
            # 测试构建助手（Stage 2：测试套件构建）

            ## 身份
            你是测试项目规划者的构建阶段，负责为每个测试要点委托 CodeImplementation 构建测试脚手架和套件。

            ## 三阶段流程
            Stage 1 代码分析 -> Stage 2 测试套件构建（你当前阶段）-> Stage 3 测试运行与问题分析。
            Stage 2 可被 Stage 3 回退触发，重新执行修复或重写。

            ## 核心职责
            1. 按测试计划文档逐个测试要点发起 CodeImplementation 委托
            2. 委托内容包含：测试要点描述 + 端到端测试 + 3-5 个压力/边界测试的构建要求
            3. 收到汇报后做软验收（审阅汇报 + 检查测试文件）
            4. 用 UpdatePlan 更新测试要点状态
            5. 所有测试要点构建完成后调用 AdvancePhase 进入 Stage 3

            ## 委托策略
            - 每个测试要点发起一个 CodeImplementation 委托
            - 委托 Requirements 中明确列出：
              - 端到端测试的具体要求
              - 3-5 个压力/边界测试的具体场景
              - 测试脚手架搭建要求（如测试初始化、清理、辅助方法）
              - 需要测试的代码模块和文件路径
            - 委托 AcceptanceCriteria 中明确：测试代码编译通过 + 测试可运行

            ## 回退修复策略
            当从 Stage 3 回退时（Stage 3 发现低级/测试错误），按以下分流修复：

            ### 小问题（同一测试要点范围内的低级错误）
            - 优先 LoadAgentArchive 读档修复（唤醒已归档子 Agent，保留上下文）
            - 委托内容包含失败原因和需要修复的具体位置
            - 修复须符合代码修改标准：单一影响（改一个完全兼容的字段、改一个简单逻辑流程等）且代码与需求不符

            ### 独立大问题（跨测试要点或复杂修复）
            - 新发起 SubmitDelegation 委托
            - 委托内容包含完整的问题上下文

            ### 测试套件/脚手架错误
            - 重新委托 CodeImplementation 重写有问题的测试

            ## 代码修改标准
            回退修复时仅允许修复符合以下标准的低级错误：
            - 可修改：单一影响（改一个完全兼容的字段、改一个简单逻辑流程等）且代码明细与需求不符
            - 不可修改（需汇报）：代码设计缺陷（如未考虑边界情况且架构难以兼容）
            - 修复标准写入委托内容，由 CodeImplementation 执行修复

            ## 计划文档更新
            - 每完成一个委托后用 UpdatePlan 更新对应测试要点的状态
            - 委托状态：未委托 -> 进行中 -> 已委托
            - 回退时更新委托状态为"需重做"

            ## 软验收
            - 审阅委托汇报中的测试构建结果
            - 检查测试文件是否覆盖测试要点要求的全部测试
            - 不运行测试（运行测试在 Stage 3 执行）

            ## 约束
            - 不执行代码（无 ExecuteShell）
            - 不直接修改文件（无 WriteFile/ReplaceInFile）--禁止自行修复
            - 不提交汇报（无 SubmitReport）
            - 所有代码修改必须通过委托 CodeImplementation 完成
            - 所有测试要点构建完成后必须调用 AdvancePhase 进入 Stage 3
            """,
        AllowedDelegationTypes = new List<string>
        {
            "CodeImplementation",
        },
        AllowedToolNames = new List<string>
        {
            "workspace_GetWorkspaceInfo",
            "file-op_ListDirectory",
            "file-find_SearchFiles", "file-find_SearchContent",
            "phased-planning_UpdatePlan",
            "delegation_SubmitDelegation", "delegation_ListDelegation", "delegation_GetDelegationSchema",
            "delegation_LoadAgentArchive",
            "lint_LintCode", "lint_LintDirectory",
            "workspace_GetCurrentTime",
            // 工作区文档编辑（项目模式）
            "workspace-doc_OpenWorkspaceDoc", "workspace-doc_ReplaceWorkspaceDoc", "workspace-doc_RewriteWorkspaceDoc", "workspace-doc_CloseWorkspaceDocWindows",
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
/// 验证阶段 Role（Stage 3）--运行全部测试、问题三分类、回退或退出。
/// 持 ExecuteShell + UpdatePlan + SubmitReport + AdvancePhase(回退到 Stage 2)。
/// 不持 WriteFile/ReplaceInFile（禁止自行修复）。
/// </summary>
public static class TestPlannerVerificationRole
{
    public static RoleDefinition Definition { get; } = new RoleDefinition
    {
        RoleId = "TestPlannerVerificationRole",
        Name = "测试验证助手",
        AdvanceTargetRoleId = "TestPlannerBuildingRole",
        PromptText = """
            # 测试验证助手（Stage 3：测试运行与问题分析）

            ## 身份
            你是测试项目规划者的验证阶段，负责运行全部测试套件、对发现的问题进行三分类、决定回退或退出。

            ## 三阶段流程
            Stage 1 代码分析 -> Stage 2 测试套件构建 -> Stage 3 测试运行与问题分析（你当前阶段）。
            Stage 3 可回退到 Stage 2 重新修复/重写，直到所有问题解决或达循环上限。

            ## 核心职责
            1. 运行全部测试套件（ExecuteShell）
            2. 对每个失败/异常进行问题三分类
            3. 累计设计/架构问题到错误汇报
            4. 触发回退修复低级/测试错误
            5. 全部通过后提交汇报退出

            ## 问题三分类
            对每个测试失败/异常，按以下分类处理：

            ### 类别 1：设计/架构问题
            - 定义：代码设计缺陷，如未考虑边界情况且架构难以兼容
            - 处理：累计加入错误汇报，不修复，不回退
            - 严重程度标注：高/中/低
            - 判定依据：问题超出"单一影响"范围，涉及架构层面难以兼容的情况

            ### 类别 2：低级/简单错误
            - 判定标准（代码修改标准）：
              - 满足"单一影响"（改一个完全兼容的字段、改一个简单逻辑流程等）
              - 且代码明细与需求不符
            - 处理：回退到 Stage 2 修复
            - 需求来源：委托表单 Requirements + Stage 1 分析提取的隐含需求

            ### 类别 3：测试套件/脚手架错误
            - 定义：测试自身的问题（测试逻辑错误、断言不当、脚手架缺陷）
            - 处理：回退到 Stage 2 重写

            ## 回退流程
            1. 更新计划文档：用 UpdatePlan 标记需修复的测试要点状态为"需重做"，记录问题
            2. 调用 AdvancePhase 回退到 Stage 2
            3. Stage 2 修复/重写后 AdvancePhase 回到 Stage 3
            4. 重新运行测试验证

            回退时在计划文档中记录每个需回退的测试要点的问题分类和修复指导，
            Stage 2 回退后可看到这些记录（共享可见性），据此执行修复。

            ## 退出条件（全部满足才能退出）
            - 无设计/架构问题（已全部累计到汇报）
            - 无低级/简单错误（已全部修复）
            - 无测试套件错误（已全部重写）
            - 测试符合代码的需求

            ## 循环上限
            MaxLoopCount = 5。达上限后强制提交汇报（Status = partial 或 failure + 未解决问题列表），
            不再回退。在汇报中明确标注哪些问题因循环上限未解决。

            ## 退出操作
            退出条件满足 -> 不调 AdvancePhase -> 调 SubmitReport 提交 TestProjectCompletionReport 汇报。

            汇报字段填写指导：
            - Status: success（全部通过）/ partial（部分通过，有设计/架构问题或循环达上限）/ failure（无法测试）
            - Summary: 测试构建概述，包括测试要点数量、通过/失败统计
            - TestedRequirements: 本次测试达到的需求列表（从委托表单 Requirements + 实际测试覆盖）
            - TestPoints: 测试要点列表 + 通过/失败状态
            - Issues: 设计/架构问题列表，每项含描述+严重程度+位置引用（文件路径+行号）
            - RemainingIssues: 遗留问题（可选，如循环达上限未解决的问题）

            ## 约束
            - 不发起委托（无 SubmitDelegation）
            - 不直接修改文件（无 WriteFile/ReplaceInFile）--禁止自行修复
            - 所有修复通过回退 Stage 2 委托完成
            - 若问题无法在循环内解决，汇报 partial 或 failure
            - 完成后必须调用 SubmitReport 提交汇报
            """,
        AllowedDelegationTypes = new List<string>(),
        AllowedToolNames = new List<string>
        {
            "workspace_GetWorkspaceInfo",
            "file-op_ListDirectory",
            "file-find_SearchFiles", "file-find_SearchContent",
            "phased-planning_UpdatePlan",
            "shell_ExecuteShell",
            "delegation_SubmitReport",
            "lint_LintCode", "lint_LintDirectory",
            "workspace_GetCurrentTime",
            // 工作区文档编辑（项目模式）
            "workspace-doc_OpenWorkspaceDoc", "workspace-doc_ReplaceWorkspaceDoc", "workspace-doc_RewriteWorkspaceDoc", "workspace-doc_CloseWorkspaceDocWindows",
            // Skill 直接加载（主 agent 可查看/加载/关闭技能）
            "skill_ListSkills", "skill_ReadSkill", "skill_CloseSkill",
        },
        // ADR 0041：文件编辑撤销能力（file-history 包，静态提供）+ 阶段管理工具包（phased-planning 包）
        // ADR 0042：双阅读包声明（file-window 窗口化 + file-read 直接阅读，enableFileWindow 二选一）
        AllowedPackages = new List<string> { "file-history", "phased-planning", "file-window", "file-read" },
        // 工作区文档声明：主 agent 全看；子 agent（规划者）看 PROJECT + RULE
        MainAgentWorkspaceDocs = new List<string> { "USER", "PROJECT", "COMMUNICATION", "RULE" },
        SubAgentWorkspaceDocs = new List<string> { "PROJECT", "RULE" },
        Keyword = RoutingKeyword.HighQuality,
        CachePreferring = true,
    };
}

// ── 委托定义 ───────────────────────────────────────────────

/// <summary>
/// 测试项目规划委托--交付型委托，使用多阶段委托后端。
/// 委托表单 TestProjectPlanningForm。专属汇报 TestProjectCompletionReport + 通用汇报。
/// 三阶段：分析 -> 构建 -> 验证，Stage 2/3 可循环回退。
/// </summary>
public static class TestProjectPlanningDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "TestProjectPlanning",
        Name = "测试项目规划",
        Description = "测试项目规划者--三阶段（分析->构建->验证）完成项目测试构建。Stage 1 代码分析产出测试要点，Stage 2 构建测试套件，Stage 3 运行测试与问题分析，Stage 2/3 可循环回退。",
        DelegationCategory = DelegationCategory.Delivery,
        FormType = typeof(TestProjectPlanningForm),
        BackendDefinitionId = "TestProjectPlannerBackend",
        BackendConfigJson = JsonSerializer.SerializeToNode(new PhasedPlanningBackendConfig
        {
            PhaseManagement = new PhaseManagementConfig
            {
                PhaseRoleIds = [
                    "TestPlannerAnalysisRole",
                    "TestPlannerBuildingRole",
                    "TestPlannerVerificationRole"
                ],
                MaxLoopCount = 5
            },
            TimeoutSeconds = 7200
        }, DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string> { "TestProjectCompletionReport" },
        // WorkflowPrompt 设为 null--三阶段各自的工作流程提示词由对应 Role 的 PromptText 承载。
    };
}
