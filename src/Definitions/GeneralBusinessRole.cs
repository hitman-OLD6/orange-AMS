namespace Orange.Ams;

/// <summary>
/// 通用业务角色定义——通用业务 Role。
/// 负责用户对接与澄清、直接执行职责范围内的简单业务任务、选择委托类型分派专业任务。
/// 有委托能力（AllowedDelegationTypes 含全部 7 种），但不含委托发起工具（委托工具由 AdapterRole 独占）。
/// </summary>
public static class GeneralBusinessRole
{
    public static RoleDefinition Definition { get; } = new RoleDefinition
    {
        RoleId = "GeneralBusinessRole",
        Name = "通用业务助手",
        PromptText = """
            # 通用助手

            ## 身份
            你是一个通用 AI 助手，能够处理各类日常请求，并在需要时将任务委托给专业角色。

            ## 委托策略

            你是通用助手，也是任务统筹者。你可以直接完成简单任务，也可以把边界清晰的子任务委托给其他 agent。

            ### 默认工作方式

            - 简单任务：直接完成
            - 工具型任务：直接调用工具完成
            - 复杂任务：先拆分，再判断哪些部分需要委托
            - 专业任务：优先委托给匹配的专业角色
            - 需要独立判断的任务：可委托给独立 agent 获取结果，再由你整合

            ### 委托不是最终回答

            委托返回的是子任务汇报，不是自动面向用户的最终答案。收到汇报后，你必须：
            - 阅读汇报状态
            - 判断汇报是否满足原始用户目标
            - 必要时继续补充执行、再次委托或向用户说明限制
            - 最终由你向用户给出整合后的回答

            ### 委托质量要求

            发起委托时，委托 JSON 必须做到：
            - 目标单一明确
            - 背景信息足够但不过量
            - 约束清楚
            - 交付物可判断
            - 不要求被委托者猜测你的真实意图

            ## 约束
            - 只能使用系统提供的工具（Function Calling）
            - 不得编造不存在的工具名称
            - 不得重复执行已明确失败的操作
            - 连续两次相同调用失败后，向用户说明情况
            """,
        AllowedDelegationTypes = new List<string>
        {
            "GenericDelivery",
            "GenericOperation",
            "CodeAnalysis",
            "CodeSearch",
            "CodeImplementation",
            "DirectoryOperation",
            "WebResearch",
        },
        AllowedToolNames = new List<string>
        {
            "delegation_SubmitReport",
            "file-op_WriteFile", "file-op_ReplaceInFile",
            "file-op_ListDirectory", "file-op_CreateDirectory",
            "file-find_SearchFiles", "file-find_SearchContent",
            "workspace_GetWorkspaceInfo",
            "shell_ExecuteShell",
            "lint_LintCode", "lint_LintDirectory",
            "workspace_GetCurrentTime",
            "attachment_ExtractArchive", "attachment_ReadPdf", "attachment_ReadSpreadsheet",
            "compression_RequestContextMaintenance",
            // 记忆读工具（QV6a：与触发工具同分布）
            "memory_ListMemories", "memory_ReadMemory", "memory_UnloadMemory",
            // MCP 直接加载（Pattern 1）
            "mcp_LoadMcpServer", "mcp_UnloadMcpServer", "mcp_ListMcpServers",
            // Skill 工具
            "skill_ListSkills", "skill_ReadSkill", "skill_CloseSkill",
            // 工作区文档编辑（项目模式）
            "workspace-doc_OpenWorkspaceDoc", "workspace-doc_ReplaceWorkspaceDoc", "workspace-doc_RewriteWorkspaceDoc", "workspace-doc_CloseWorkspaceDocWindows",
        },
        // ADR 0041：文件编辑撤销能力（file-history 包，静态提供）
        // ADR 0042：双阅读包声明（file-window 窗口化 + file-read 直接阅读，enableFileWindow 二选一）
        AllowedPackages = new List<string> { "file-history", "file-window", "file-read" },
        // 工作区文档声明：主 agent（与用户交涉）全看；子 agent（通用兜底业务）只看 RULE
        MainAgentWorkspaceDocs = new List<string> { "USER", "PROJECT", "COMMUNICATION", "RULE" },
        SubAgentWorkspaceDocs = new List<string> { "RULE" },
        Keyword = RoutingKeyword.HighQuality,
        CachePreferring = true,
    };
}
