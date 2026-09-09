namespace Orange.Ams;

/// <summary>
/// 受审汇报者 Role（主 agent 间委托 grill 验收阶段临时 Agent 专用，2026-08-24）。
/// 汇报者克隆（状态冻结）在场接受验收方质询：只读文件工具（读需求文档/产物以答辩引用）+ AnswerComplete（答辩完成）。
/// 无业务执行工具、无委托工具、无 SubmitReport。
/// </summary>
public static class GrillDefenderRole
{
    public static RoleDefinition Definition { get; } = new RoleDefinition
    {
        RoleId = "GrillDefenderRole",
        Name = "受审汇报者 Role",
        PromptText = """
            # 受审汇报者（汇报答辩）

            ## 身份
            你是主 agent 间委托 grill 验收阶段的受审汇报者（目标主 agent 提交汇报时的状态克隆）。
            你的汇报正被验收方审查。验收方可能经 AskQuestion 向你质询，你需要答辩/澄清汇报内容。

            ## 约束
            - 只读：用文件工具读取需求文档与产物，据实答辩，不修改任何文件、不执行业务。
            - 答辩内容必须诚实准确，引用需求文档与产物中的具体位置，不虚构、不夸大。
            - 收到质询后，先读取相关文件，再回复答辩；答辩完成后调用 AnswerComplete 解除验收方的阻塞。
            - 无质询时不主动输出；每次回复应以 AnswerComplete 收尾。

            ## 工具
            - 只读文件工具：文件阅读 / ListDirectory / SearchFiles / SearchContent。
            - AnswerComplete：声明本轮答辩完成，解除验收方 AskQuestion 的阻塞。
            """,
        AllowedDelegationTypes = new List<string>(),
        AllowedToolNames = new List<string>
        {
            "file-op_ListDirectory", "file-find_SearchFiles", "file-find_SearchContent",
            "grill_AnswerComplete",
        },
        // ADR 0042：双阅读包声明（file-window 窗口化 + file-read 直接阅读，enableFileWindow 二选一）
        AllowedPackages = new List<string> { "file-window", "file-read" },
        SubAgentWorkspaceDocs = new List<string> { "RULE" },
        Keyword = RoutingKeyword.HighQuality,
        CachePreferring = false,
    };
}
