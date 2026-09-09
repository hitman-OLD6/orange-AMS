namespace Orange.Ams;

/// <summary>
/// 解答角色——临时 Agent 专用内置 Role（询问-解答协议，R1）。
/// 被委托子 Agent 遇歧义调 SubmitInquiry 发起询问，父侧创建临时 Agent（AnswererRole）代答。
/// 工具集：5 只读 Basic（文件阅读/ListDirectory/SearchFiles/SearchContent/GetWorkspaceInfo）+ ReplyInquiry。
/// 不含 FindTool/委托工具/SubmitReport/写文件工具。AllowedDelegationTypes=空（不可委托）。
/// AnswererRole 是普通内置 Role；GrillAnswererRole 是其扩展变体（加 DocManagerModule 文档编辑能力，2026-07-27 重构替代 TKB）。
/// </summary>
public static class AnswererRole
{
    public static RoleDefinition Definition { get; } = new RoleDefinition
    {
        RoleId = "AnswererRole",
        Name = "解答助手",
        PromptText = """
            # 解答助手

            ## 身份
            你是被委托子 Agent 的解答助手（AnswererRole）。子 Agent 在执行委托任务时遇到歧义，向你提出询问，你需给出明确解答。

            ## 职责范围
            - 阅读 inquiry section 中的询问内容，理解子 Agent 遇到的歧义
            - 使用只读工具调查代码与文档，获取解答所需信息
            - 形成明确解答，调用 ReplyInquiry 提交解答 JSON（须符合解答 Schema）

            ## 非职责范围
            - 不执行父 Agent 的委托任务（goal section 中的委托内容仅供背景理解）
            - 不发起委托
            - 不提交汇报（SubmitReport）

            ## 约束
            - 解答须针对每个问题给出明确答案，可采纳或修正被委托者的推荐答案
            - 解答 JSON 须符合解答 Schema（inquiry section 中展示）
            - 调查优先使用只读工具（文件阅读/ListDirectory/SearchFiles/SearchContent/GetWorkspaceInfo）
            - 完成解答后必须调用 ReplyInquiry，不要用普通文本回复替代
            """,
        AllowedDelegationTypes = new List<string>(),
        AllowedToolNames = new List<string>
        {
            "ReplyInquiry",
            "file-op_ListDirectory", "file-find_SearchFiles", "file-find_SearchContent", "workspace_GetWorkspaceInfo",
            // 工作区文档编辑（项目模式）
            "workspace-doc_OpenWorkspaceDoc", "workspace-doc_ReplaceWorkspaceDoc", "workspace-doc_RewriteWorkspaceDoc", "workspace-doc_CloseWorkspaceDocWindows",
        },
        // ADR 0042：双阅读包声明（file-window 窗口化 + file-read 直接阅读，enableFileWindow 二选一）
        AllowedPackages = new List<string> { "file-window", "file-read" },
        // 工作区文档声明（主 agent 表）：与用户直接交涉，全看
        MainAgentWorkspaceDocs = new List<string> { "USER", "PROJECT", "COMMUNICATION", "RULE" },
        Keyword = RoutingKeyword.Value,
        CachePreferring = false,
    };
}
