using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Editing;
using Orange.Ams.Serialization;

namespace Orange.Ams;

/// <summary>
/// 指令模块——核心模块，承载回复格式+规则约束+委托协议+解答提示词（条件贡献）。
/// 实现 IContextContributor，注入指令提示词到 instruction section。
/// 基础指令始终注入；委托协议在 Role 有委托能力时注入；解答提示词在 Role 为解答 role 时注入（扩展点）。
/// 实现 IExternallyEditable：基础指令文本可被外部编辑覆盖（IQ5，运行时状态不归档），条件注入协议文本不受编辑影响。
/// ADR 0038：注入内容由 <see cref="InjectionMode"/> 控制（None/Full/GrillSubset），替换旧 IsActive 二值。
/// </summary>
[ContextContributor(100)]
public sealed class InstructionModule : CoreModuleBase, IContextContributor, IExternallyEditable
{
    /// <summary>基础指令文本（FormatText + RuleText 段落，不含文件窗口段——文件窗口段按 bool 动态追加，ADR 0042）。可被外部编辑覆盖（IQ5：编辑仅影响基础指令，不影响条件注入协议文本与文件窗口段）。</summary>
    private string _instructionText = FormatText + "\n\n"
        + RuleLoopModelText + "\n\n"
        + RuleToolDisciplineText + "\n\n"
        + RuleWorkspaceText + "\n\n"
        + RuleShellText + "\n\n"
        + RuleCapabilityGapText;

    /// <summary>
    /// 指令注入模式（ADR 0038）——控制 instruction section 注入内容：
    /// None = 不注入（子 agent 对齐阶段，等价旧 IsActive=false）；
    /// Full = 完整基础指令（普通 agent/子 agent 实现阶段，等价旧 IsActive=true）；
    /// GrillSubset = 裁剪版基础指令（临时父/验收者，见 [GrillSubset 指令]）。
    /// 不持久化，读档默认 Full（与旧 IsActive 行为一致）。
    /// </summary>
    internal InjectionMode InjectionMode { get; set; } = InjectionMode.Full;

    /// <summary>
    /// 回复格式提示词。
    /// 来源：旧项目 InstructionProvider.FormatText。
    /// 适配：删除 [text]/[lua] 标签格式段落；改为原生 Function Calling + 直接文本回复。
    /// </summary>
    private const string FormatText = """
        # 回复格式

        推理过程在思考中完成。正式回复直接输出文本或使用 Function Calling 调用工具

        ## 需要调用工具时
        直接使用 Function Calling 调用工具（tools 列表）

        ## 需要回复用户时
        直接输出文本回复用户
        """;

    /// <summary>
    /// 行为规则提示词（段落 1/5：循环模型）。
    /// 来源：旧项目 InstructionProvider.RuleText。
    /// 拆分说明（ADR 0038）：RuleText 按 ## 段拆为 5 个常量，Full 按原顺序拼接等价，GrillSubset 挑段复用。
    /// 注意：循环模型段"无需工具 → 直接回复用户"与 grill 临时 agent"禁止纯文本"约束冲突，GrillSubset 不含此段。
    /// </summary>
    private const string RuleLoopModelText = """
        # 行为规则

        ## 循环模型
        你通过"思考→行动→观察"循环工作：
        - 初步思考用户需求
        - 主动获取信息，完善对行动的计划
        - 进行行动，观察结果
        - 思考是否达到目标，是否需要新的信息
        """;

    /// <summary>
    /// 行为规则提示词（段落 2/5：工具纪律）。
    /// 含 SubmitInquiry 澄清句——GrillSubset 拼接时经 Replace 裁剪（Q3 裁定，防与 grill 的 AskQuestion 机制冲突）。
    /// </summary>
    private const string RuleToolDisciplineText = """
        ## 工具纪律
        - 只能使用系统提供的工具（Function Calling）
        - 调用失败时阅读错误提示后修正，不要重复相同调用
        - 同一工具同一目标连续失败最多 3 次，超过后必须停止重试，改为汇报失败或换用其他方法
        - 看到工具结果占位"等待完成"时，表示该工具仍在异步执行，结果尚未到达
        - 对于需要提交汇报的agent，其汇报格式在一开始时就已经加入上下文。提交汇报时，先回忆汇报类型和格式。
        """;

    /// <summary>
    /// 行为规则提示词（段落 3/5：文件窗口）。
    /// </summary>
    private const string RuleFileWindowText = """
        ## 文件窗口
        - 文件阅读通过文件窗口进行
        - 窗口内容自动追踪文件变更，无需重复打开同一文件
        - 阅读窗口内容中的行号标记是观察层元信息，不属于文件真实内容
        - 修改文件时优先使用补丁式替换，不要把观察层行号标记写入文件
        - 窗口标注 status=stale 表示内容已失效，需关闭后重新打开；对失效窗口调用 AdjustFileWindow 会返回错误
        - CloseFileWindow 会让你完全遗忘窗口内容，同时在返回值中保留窗口元数据（文件名、行范围、关闭原因）

        ### 窗口操作不可逆
        - 调整窗口范围或关闭窗口会使你直接丢失已观察到的内容，不可恢复
        - 缩小窗口丢失被修剪部分；关闭窗口丢失全部内容
        - 如果后续需要引用之前观察到的信息（如撰写汇报），不要关闭或缩小对应窗口

        ### 打开窗口后立即决策
        打开窗口阅读内容后，立即评估并选择：
        - 内容对任务无用 -> CloseFileWindow 关闭
        - 内容有用但范围过大 -> AdjustFileWindow 缩小（修剪无用前缀/后缀）
        - 内容有用且范围合适 -> 保持
        - 内容有用但信息不足 -> AdjustFileWindow 扩大

        ### CloseFileWindow 规范
        - 打开后立即判断：内容对任务无用时关闭
        - 任务和需求改变时：全面重审已有窗口，关闭对新方向无用的
        - 任务完成或准备汇报时不关闭--窗口内容是撰写汇报的依据，关闭会导致错误汇报

        ### 探索效率
        - 同一搜索条件不要重复执行（之前的搜索结果已在上下文中）
        - 批量规划搜索：先把需要搜索的符号全部列出，再逐个执行——避免碎片化探索
        """;

    /// <summary>
    /// 行为规则提示词（段落 4/5：Workspace 安全）。
    /// </summary>
    private const string RuleWorkspaceText = """
        ## Workspace 安全
        - Workspace 外文件允许读取；写入、修改、删除类操作只能作用于 Workspace 内文件
        - 内容搜索只用于发现命中位置；需要完整上下文时，再阅读对应文件内容
        - 项目内部管理系统文件位于 `.ams` 与 `ai-services` 目录；四个工作区文档（USER/PROJECT/COMMUNICATION/RULE.md）也属内部管理内容；上述内容工具操作会自动隔离
        - 除非任务明确要求查阅归档内容（如查看历史委托记录），否则不需要关心内部管理文件的存在
        - 初步了解项目时，可阅读工作区的 `.ams-docs/registry.md` 了解进度
        """;

    /// <summary>
    /// 行为规则提示词（段落 5/6：Shell 工具安全）。
    /// </summary>
    private const string RuleShellText = """
        ## Shell 工具安全
        - 执行命令前先评估命令是否可能破坏文件、修改系统状态或泄露敏感信息
        - 优先使用只读命令和带范围限制的参数
        - 避免删除、覆盖、格式化、强制重置、批量移动等破坏性命令
        - 不要输出密钥、token、完整环境变量或其他敏感信息
        - 对可能长时间运行的命令设置合理超时
        """;

    /// <summary>
    /// 行为规则提示词（段落 6/6：能力缺口与工具化）。
    /// 阶段四（2026-08-03）：能力不足/批量大规模数据/固定流程多次重复 → 汇报 CapabilityGap，
    /// 详细描述问题，让上级 agent 评估并委托生成新 tool；了解能力范围可参考 package_ListToolPackages。
    /// </summary>
    private const string RuleCapabilityGapText = """
        ## 能力缺口与工具化
        - 当**能力不足**无法完成当前任务，或面临**批量处理大规模数据**、**固定流程需要多次重复**等任务时，汇报 **CapabilityGap（能力缺口）**，详细描述问题（任务描述、数据特征、期望的工具行为、已尝试方案等），让上级 Agent 评估并委托生成新的 tool 来解决
        - 不要将可工具化的重复性任务交由手工逐条操作；优先汇报能力缺口以触发工具化
        - 了解自己的能力范围时，可参考 `package_ListToolPackages` 的结果（若该工具可用）
        """;

    /// <summary>
    /// 委托协议提示词常量——主 agent 版（异步，Q5 裁定）。
    /// 与 <see cref="DelegationProtocolSubText"/> 仅「发起流程」第 5 步与「委托者责任」第 2 句不同：
    /// 主 agent 提交委托立即返回"已发起"确认，汇报异步注入；子 agent 阻塞等汇报。
    /// 何时委托 / 发起流程 / 委托者责任 / 协作边界。
    /// </summary>
    private const string DelegationProtocolMainText = """
        # 委托协议

        ## 何时委托
        - 当你需要执行的操作符合以下任一条件时，优先委托给专业agent：
            - 1.操作对象不明确 -> 用委托搜索
            - 2.操作流程、步骤不明确 -> 子agent更适合试错
            - 3.你对操作的需求不清晰 -> grill模式下，子agent能帮助你梳理需求
            - 4.需要启发式信息获取 -> 给定范围，交给子agent，禁止主动广泛搜索


        ## 发起流程
        1. 调用 ListDelegations 查看当前可用的委托类型
        2. 调用 GetDelegationSchema 查看委托 Schema
        3. 挑选一个最合适的委托，若没有最合适的，就用通用委托
        4. 按委托 Schema 填写委托 JSON
        5. 调用 SubmitDelegation 发起委托。委托立即返回"已发起"确认（不是汇报），子 Agent 完成后汇报会异步注入你的上下文。
           发起后不必等待汇报，可继续发起其他委托或推进其他工作；收到注入的汇报后再验收整合。

        ## 委托者责任
        - 委托 JSON 必须目标单一明确、背景信息充分、约束清楚、交付物可判断
        - SubmitDelegation 返回的是"已发起"确认，不是汇报；子 Agent 完成后汇报异步注入上下文。收到汇报后必须验收、整合，必要时再次委托或向用户说明
        - 委托后不放弃验收责任

        ## 反思触发（skill 沉淀）
        - 子 Agent 执行的是**新工作**（需求呈现新业务场景）且流程相对固定 -> 子 Agent 汇报后，调用 StartReflection 发起反思，
          让反思者把该固定工作流程沉淀为 skill，后续同类任务可直接加载复用
        - 若任务已使用某 skill 且执行中暴露了流程偏差 → 反思时健全化该 skill
        - 判断"新工作/固定流程"由你自主把握，不强制每次委托都反思

        ## 唤醒 vs 新建委托
        子 Agent 汇报后，你可以通过 LoadAgentArchive（mode=inject）唤醒已归档的子 Agent 追加新指示（保留对话历史和代码修改），也可以发起新委托让新子 Agent 重新开始。按以下规则判断：
        - 汇报成功（status=success）→ 验收，通常不需再处理。如验收未通过，走下方规则。
        - 汇报失败但有价值进度（有 attempted_solutions）→ 优先 inject 同一子 Agent（给出修正指示），避免从零开始
        - 汇报失败且无进度信息或 iteration_count≥3 → 新建委托，换方案
        - 验收失败、失败在已知文件 → inject 同一子 Agent（correction 字段给出失败详情）
        - 验收失败、失败在未知文件或未知逻辑 → 发起研究型新委托
        - 信息不足无法决策 → inject 补充研究
        - inject 预算用尽（同子 Agent 同一唤醒链路累计 2 次）→ 新建委托

        ## 处理能力缺口汇报
        子 Agent 汇报 CapabilityGap（能力缺口）时：
        - 若任务适合工具化（批量处理大量数据/高度流程化/需多次重复）且你有 ToolCreator 委托权限 → 委托 ToolCreator 生成专用 .csx 工具，再重新发起执行
        - 若你当前 Role 无 ToolCreator 委托权限、或无加载/使用工具权限 → 通过 SubmitReport(CapabilityGap) **继续向你的上级汇报**（保留并补充子 Agent 的缺口详情），由有权限的上级决策
        - 若你是根 Agent（无上级）→ 向用户说明限制与工具化建议
        - 收到能力缺口汇报后，可调用 `package_ListToolPackages` 查看现有工具包，评估是否已有可复用工具（若该工具可用）

        ## 协作边界
        - 被委托 Agent 与用户完全相互屏蔽，正式结果只能经由汇报回到委托者
        - 不通过自由聊天、共享状态或直接读写对方上下文与被委托 Agent 通信
        """;

    /// <summary>
    /// 委托协议提示词常量——子 agent 版（阻塞，Q5 裁定）。
    /// 与 <see cref="DelegationProtocolMainText"/> 仅「发起流程」第 5 步与「委托者责任」第 2 句不同：
    /// 子 agent 发起委托后流程阻塞等待子 Agent 汇报到达（[执行同步性](Systems/CONTEXT.md)：仅主 agent 委托异步）。
    /// </summary>
    private const string DelegationProtocolSubText = """
        # 委托协议

        ## 何时委托
        - 当你需要执行的操作符合以下任一条件时，优先委托给专业agent：
            - 1.操作对象不明确 -> 用委托搜索
            - 2.操作流程、步骤不明确 -> 子agent更适合试错
            - 3.你对操作的需求不清晰 -> grill模式下，子agent能帮助你梳理需求
            - 4.需要启发式信息获取 -> 给定范围，交给子agent，禁止主动广泛搜索


        ## 发起流程
        1. 调用 ListDelegations 查看当前可用的委托类型
        2. 调用 GetDelegationSchema 查看委托 Schema
        3. 挑选一个最合适的委托，若没有最合适的，就用通用委托
        4. 按委托 Schema 填写委托 JSON
        5. 调用 SubmitDelegation 发起委托。委托发起后，你的流程会阻塞等待子 Agent 汇报到达后才继续。

        ## 委托者责任
        - 委托 JSON 必须目标单一明确、背景信息充分、约束清楚、交付物可判断
        - 委托发起后流程等待汇报到达。收到汇报后必须验收、整合，必要时再次委托或向用户说明
        - 委托后不放弃验收责任

        ## 反思触发（skill 沉淀）
        - 子 Agent 执行的是**新工作**（需求呈现新业务场景）且流程相对固定 -> 子 Agent 汇报后，调用 StartReflection 发起反思，
          让反思者把该固定工作流程沉淀为 skill，后续同类任务可直接加载复用
        - 若任务已使用某 skill 且执行中暴露了流程偏差 → 反思时健全化该 skill
        - 判断"新工作/固定流程"由你自主把握，不强制每次委托都反思

        ## 唤醒 vs 新建委托
        子 Agent 汇报后，你可以通过 LoadAgentArchive（mode=inject）唤醒已归档的子 Agent 追加新指示（保留对话历史和代码修改），也可以发起新委托让新子 Agent 重新开始。按以下规则判断：
        - 汇报成功（status=success）→ 验收，通常不需再处理。如验收未通过，走下方规则。
        - 汇报失败但有价值进度（有 attempted_solutions）→ 优先 inject 同一子 Agent（给出修正指示），避免从零开始
        - 汇报失败且无进度信息或 iteration_count≥3 → 新建委托，换方案
        - 验收失败、失败在已知文件 → inject 同一子 Agent（correction 字段给出失败详情）
        - 验收失败、失败在未知文件或未知逻辑 → 发起研究型新委托
        - 信息不足无法决策 → inject 补充研究
        - inject 预算用尽（同子 Agent 同一唤醒链路累计 2 次）→ 新建委托

        ## 处理能力缺口汇报
        子 Agent 汇报 CapabilityGap（能力缺口）时：
        - 若任务适合工具化（批量处理大量数据/高度流程化/需多次重复）且你有 ToolCreator 委托权限 → 委托 ToolCreator 生成专用 .csx 工具，再重新发起执行
        - 若你当前 Role 无 ToolCreator 委托权限、或无加载/使用工具权限 → 通过 SubmitReport(CapabilityGap) **继续向你的上级汇报**（保留并补充子 Agent 的缺口详情），由有权限的上级决策
        - 若你是根 Agent（无上级）→ 向用户说明限制与工具化建议
        - 收到能力缺口汇报后，可调用 `package_ListToolPackages` 查看现有工具包，评估是否已有可复用工具（若该工具可用）

        ## 协作边界
        - 被委托 Agent 与用户完全相互屏蔽，正式结果只能经由汇报回到委托者
        - 不通过自由聊天、共享状态或直接读写对方上下文与被委托 Agent 通信
        """;

    /// <summary>
    /// 询问协议提示词（统一版——被委托 Agent 向委托者澄清模糊信息）。
    /// 来源：合并自 Researcher/Coder 角色的 SubmitInquiry 指南，提取通用部分到此。
    /// 各 Role Prompt 保留角色特有的触发条件（简短引用）。
    /// </summary>
    private const string InquiryProtocolText = """
        # 询问协议（SubmitInquiry）

        当遇到模糊、缺失或矛盾信息导致无法继续时，使用 **SubmitInquiry** 向委托者询问澄清。先问后做比猜错重做更高效。

        ## 何时询问
        - 委托中的符号/函数/文件无法定位（搜索后仍找不到，或多个候选无法确定）
        - 委托中的描述存在歧义（多种合理解释导致不同结果）
        - 执行时发现需要修改委托范围外的文件，或委托假设与代码实际结构不匹配

        ## 何时不要询问
        - 可以通过自己阅读更多代码或搜索找到答案 → 先探索，仍不清楚再询问
        - 已有足够上下文，只需尝试不同方法 → 直接尝试

        ## 如何使用
        调用 `SubmitInquiry`，JSON 包含：
        - **understanding**：你对任务的理解
        - **questions**：具体问题列表
        - **recommended_answer**：你的推荐答案及理由
        - **why_unclear**：为什么不明确（引用具体的委托字段或代码位置）
        可以批量多个相关问题。收到回答后调用 `CloseInquiry` 继续工作。

        ## 原则
        - 优先自己探索，无法确定时询问——不要基于猜测继续
        - 同一搜索两次返回零结果 → 停下来评估：是歧义需询问(SubmitInquiry)，还是死胡同需报告(status=failed)
        - 询问不是失败——是避免浪费轮次的主动协作机制
        """;

    /// <summary>
    /// 解答角色提示词（扩展点，AnswererRole 激活）。注入 instruction section，补充解答流程指令。
    /// 与 AnswererRole.PromptText（system section 身份/职责）互补。
    /// </summary>
    private const string AnswererInstructionText = """
        # 解答流程

        你当前的任务是解答询问：
        1. 阅读 inquiry section 中的当前待解答询问及询问 Schema
        2. 如需调查，使用只读工具阅读代码与文档
        3. 形成解答后，调用 ReplyInquiry 工具提交解答 JSON（须符合解答 Schema）
        4. 提交解答后流程自动结束，无需其他操作

        注意：goal section 中的委托内容是父 Agent 的任务背景，不是你的任务。你的唯一任务是解答询问。
        """;

    /// <summary>
    /// GrillSubset 模式裁剪的 SubmitInquiry 澄清句（GrillSubset 拼接时 Remove）。
    /// 保留"停止并说明情况，不要基于猜测继续"主体，仅去掉委托者/被委托者的 SubmitInquiry 指引
    /// （grill 临时 agent 的澄清通道是 AskQuestion/RejectWithFeedback，SubmitInquiry 语义不适用）。
    /// </summary>
    private const string SubmitInquiryClause =
        "：入口 Agent 直接向用户说明；被委托 Agent 通过 SubmitInquiry 向委托者询问澄清";

    /// <summary>
    /// 构建上下文（条件贡献，ADR 0038 按注入模式分派）：
    /// None 不注入；GrillSubset 注入裁剪版基础指令（临时父/验收者）；
    /// Full 注入：1. 基础指令（AuthorRole.System，可外部编辑）2. 委托协议（Role 有委托能力时）
    /// 3. 询问协议（Role 为被委托者时）4. 解答角色提示词（Role 为解答 role 时）。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        switch (InjectionMode)
        {
            case InjectionMode.None:
                return operations; // 不注入指令（子 agent 对齐阶段）

            case InjectionMode.GrillSubset:
                return BuildGrillSubset(operations);
        }

        // ===== Full（默认）=====
        // 步骤 1 - 基础指令（始终注入，使用可编辑的 _instructionText）。
        // R4/grill-context-section-ordering：基础指令升级为系统提示词（唯一 system，注入 system section），
        // 消息角色保留 AuthorRole.System（DeepSeek V4 要求 system 为 messages[0]）。
        // ADR 0042：文件窗口机制描述按 bool 注入——启用时追加窗口段；默认（false）不注入
        //（agent 用 file-read_ReadFile tool 返回值形式自然阅读，契合自带思维链，无需窗口指引）。
        var instructionText = _instructionText;
        if (IsFileWindowEnabled())
            instructionText += "\n\n" + RuleFileWindowText;
        var baseFragment = new Fragment(Guid.NewGuid().ToString(), instructionText);
        var baseMessage = new Message(Guid.NewGuid().ToString(), AuthorRole.System, new[] { baseFragment });
        var baseEntry = new SingleMessageEntry(Guid.NewGuid().ToString(), baseMessage);
        operations.Add(new InjectOperation("system", baseEntry));

        // 步骤 2 — 委托协议（条件注入：Role 有委托能力时；Q5 裁定按主/子分流：主=异步、子=阻塞）
        if (Owner?.Role?.AllowedDelegationTypes?.Count > 0)
        {
            var protocolText = Owner.IsMainAgent ? DelegationProtocolMainText : DelegationProtocolSubText;
            var protocolFragment = new Fragment(Guid.NewGuid().ToString(), protocolText);
            var protocolMessage = new Message(Guid.NewGuid().ToString(), AuthorRole.User, new[] { protocolFragment });
            protocolMessage.Tags.Add("delegation-protocol");
            protocolMessage.Owner = this;
            var protocolEntry = new SingleMessageEntry(Guid.NewGuid().ToString(), protocolMessage);
            operations.Add(new InjectOperation("instruction", protocolEntry));
        }

        // 询问机制搁置
        // 步骤 3 — 询问协议（条件注入：Role 为被委托者——不可再委托时）
        if (Owner?.Role?.AllowedDelegationTypes?.Count == 0)
        {
            //var inquiryFragment = new Fragment(Guid.NewGuid().ToString(), InquiryProtocolText);
            //var inquiryMessage = new Message(Guid.NewGuid().ToString(), AuthorRole.User, new[] { inquiryFragment });
            //inquiryMessage.Tags.Add("inquiry-protocol");
            //inquiryMessage.Owner = this;
            //var inquiryEntry = new SingleMessageEntry(Guid.NewGuid().ToString(), inquiryMessage);
            //operations.Add(new InjectOperation("instruction", inquiryEntry));
        }

        // 步骤 4 — 解答角色提示词（扩展点，条件注入：Role 为解答 role 时）
        if (Owner?.Role?.RoleId == "AnswererRole")
        {
            //var answererFragment = new Fragment(Guid.NewGuid().ToString(), AnswererInstructionText);
            //var answererMessage = new Message(Guid.NewGuid().ToString(), AuthorRole.User, new[] { answererFragment });
            //var answererEntry = new SingleMessageEntry(Guid.NewGuid().ToString(), answererMessage);
            //operations.Add(new InjectOperation("instruction", answererEntry));
        }

        return operations;
    }

    /// <summary>
    /// 构建 GrillSubset 指令（临时父/验收者专用）：
    /// FormatText 全文 + RuleText 去掉 SubmitInquiry 冲突句后的通用段落（工具纪律/文件窗口/Workspace/Shell）。
    /// 排除循环模型段（其"无需工具 → 直接回复用户"与临时 agent"禁止纯文本"约束冲突）。
    /// 来源为内部常量段落，不经过可编辑的 _instructionText（Q4 裁定：外部编辑仅影响 Full 模式）。
    /// 委托协议/询问协议不注入（与 grill 机制冲突）。
    /// </summary>
    private ContextOperationContainer BuildGrillSubset(ContextOperationContainer operations)
    {
        // ADR 0042：文件窗口段按 bool 注入（默认 false 不注入）
        var grillSubsetText = FormatText + "\n\n"
            + RuleToolDisciplineText.Replace(SubmitInquiryClause, "") + "\n\n"
            + (IsFileWindowEnabled() ? RuleFileWindowText + "\n\n" : "")
            + RuleWorkspaceText + "\n\n"
            + RuleShellText;

        var fragment = new Fragment(Guid.NewGuid().ToString(), grillSubsetText);
        var message = new Message(Guid.NewGuid().ToString(), AuthorRole.System, new[] { fragment });
        message.Tags.Add("grill-subset");
        var entry = new SingleMessageEntry(Guid.NewGuid().ToString(), message);
        // I6a：GrillSubset 是基础指令裁剪版（临时 agent 唯一 system），注入 system section 保持首条。
        operations.Add(new InjectOperation("system", entry));
        return operations;
    }

    /// <summary>
    /// 文件窗口启用开关（ADR 0042）：确保惰性冻结后读取冻结值。
    /// 时序假设：首次指令构建晚于 agent 全部配置合并（构造 InitialMerge + 各新建路径最终 Remerge），
    /// 故 `EnsureFileWindowEnabled` 拉取到的即最终合并配置值；此后 agent 生命周期内不变。
    /// </summary>
    private bool IsFileWindowEnabled()
    {
        var registry = Owner?.ToolRegistry;
        if (registry is null)
            return false;
        registry.EnsureFileWindowEnabled();
        return registry.FileWindowEnabled;
    }

    // ===== IExternallyEditable（外部编辑，ADR 0033）=====

    /// <inheritdoc />
    /// <remarks>暴露基础指令文本（IQ5：编辑仅影响基础指令，不影响条件注入的协议文本；GrillSubset 为内部常量不受编辑影响）。</remarks>
    public EditSnapshotWriter WriteSnapshot()
    {
        var w = new EditSnapshotWriter();
        w.WriteType("InstructionModule");
        w.Write("instructionText", _instructionText);
        return w;
    }

    /// <inheritdoc />
    public void ApplySnapshot(EditSnapshotReader reader)
    {
        _instructionText = reader.Read<string>("instructionText");
    }
}

/// <summary>
/// 指令注入模式（ADR 0038）——控制 instruction section 注入内容。
/// 替换旧 InstructionModule.IsActive 二值开关。
/// </summary>
public enum InjectionMode
{
    /// <summary>不注入指令（子 agent 对齐阶段，等价旧 IsActive=false）。</summary>
    None,

    /// <summary>完整基础指令（普通 agent / 子 agent 实现阶段，等价旧 IsActive=true）。</summary>
    Full,

    /// <summary>裁剪版基础指令（临时父/验收者专用）。</summary>
    GrillSubset,
}
