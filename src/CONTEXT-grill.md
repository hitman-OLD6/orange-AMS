# Grill 模式与任务知识库术语表

grill 模式（任务级高级思考模式）下的术语定义。涵盖 CONTEXT 文件体系、双轨写入制、对齐/实现阶段、委托绑定、文档同一性、需求/实现文档管理（DocManagerModule，2026-07-27 替代 TKB）等机制。

> 注：grill 模式已迁移到新委托后端（2026-07-18）。CONTEXT 文件体系为**文件系统维护**，自由 markdown 格式（模仿 grill-with-docs skill 的 `CONTEXT.md`/`CONTEXT-MAP.md` 管理模式）。**CONTEXT-MAP 为项目级文档**（2026-07-21 裁定），per-workspace 共享，CONTEXT 目录**扁平化**（按领域命名，不再与 agent 树同构）。CONTEXT **读取使用标准文件工具**（OpenFileWindow 等），**编辑使用 [CONTEXT 包装工具](#context-包装工具context-wrapper-tool)**（限制路径到 `.ams/context/`，保证 aligner 只编辑 CONTEXT 文件）。编辑格式照抄 grill-with-docs skill 的 CONTEXT-FORMAT.md 要求。可见性模型为提示词驱动：agent 读 CONTEXT-MAP，按相关性选取并读取领域 CONTEXT。需求/实现文档使用文件系统存储（`.ams-docs/` 目录，DocManagerModule 管理，2026-07-27 重构）。
>
> **文档与 CONTEXT 的区别**（2026-07-21 裁定）：需求/实现文档本质是[委托](#委托绑定-iddelegationbindingid)的拓展，维持委托质量；CONTEXT 的目的是维护全局一致性和让任务收敛。两者正交，需区别对待。

## 基础概念

**任务（Task）**：
入口 agent 及其全部直接/间接后代构成的 agent 树，对应一个用户目标的一次执行。grill 模式的作用域单位。与"委托（单条父子边）"、"流程（固定工作流）"正交。
_Avoid_: 会话、任务实例

**grill 模式（Grill Mode）**：
任务级可选的高级思考模式，由 `TaskConfigModule.EnableGrillMode` 配置启用。启用后委托走新 grill 流程--委托提交后不直接开始业务：先生成 **Grill提问者Agent**（子 agent，初始 Role=GrillAlignerRole），同时克隆父 agent 为**临时父Agent**。双方通过 tool 手递手移交控制权轮流运作--提问者向临时父提问（基于委托内容 + GrillAlignerRole 提示词），临时父以修改子 agent 的[需求文档](#需求文档requirement-doc)作为回答（父实现文档 = 子需求文档，[文档同一性](#文档同一性document-identity)），直到提问者判定所有决策已阐明。之后切到委托要求的 Role 正常执行业务。业务完成后子 agent 直接调 `SubmitReport` 提交汇报，委托后端拦截成功类汇报并触发[验收者Agent](#验收者agentgrill-reviewer-agent)（从父 agent 克隆，Role=GrillReviewerRole）审查汇报与产物。验收确认则验收者调 `AcceptAndReport` 原样采纳子 agent 的汇报，驳回则调 `RejectWithFeedback` 返回反馈，子 agent 修改后重新提交汇报（最多 `MaxReviewRounds=5` 轮）。三阶段：对齐 -> 实现 -> 验收。未启用时无 grill 基础设施（DocManagerModule 注册、CONTEXT 目录树）、无新工具，对现有流程零影响。
_Avoid_: 深度思考（泛义）

**grill 基础设施（Grill Infrastructure）**：
`TaskConfigModule.EnableGrillMode=true` 时启用的基础设施层，包括 `DocManagerModule` 注册（需求/实现文档文件系统管理，2026-07-27 替代原 KBConnectorModule）、CONTEXT 目录树创建、需求/实现文档注入。**无论 `SubmitDelegation` 的 `useGrill` 参数是否为 true**，只要任务级 grill 模式启用，子 agent 都会获得 grill 基础设施--因为子 agent 可能向下游发起使用 grill 对齐的委托，需要 DocManagerModule 提供需求/实现文档目录。grill 基础设施使子 agent 能读取 CONTEXT 背景和需求/实现文档，但不触发对齐流程。
_Avoid_: grill 对齐流程（基础设施不含对齐阶段）

**grill 对齐流程（Grill Alignment Flow）**：
`SubmitDelegation` 的 `useGrill=true` 且[grill 基础设施](#grill-基础设施grill-infrastructure)启用时触发的对齐阶段。子 agent 以 `GrillAlignerRole` 启动，通过 `AskQuestion` 向临时父提问阐明需求，完成后 `SwitchToImplementation` 切到业务 Role。仅对文件级/类级复杂度的任务建议启用，方法级/简单委托不启用。`useGrill=false` 时子 agent 直接以业务 Role 启动，跳过对齐阶段但保留 grill 基础设施。
_Avoid_: grill 模式（此名指任务级总开关，含基础设施+对齐流程两层）

## Agent 角色

**Grill提问者Agent（Grill Questioner Agent）**：
grill 模式下子 agent 的对齐驱动力。初始 Role=GrillAlignerRole，基于委托内容 + GrillAlignerRole 提示词向[临时父Agent](#临时父agenttemp-parent-agent)提问框架性决策问题。判定对齐完成后调 `SwitchToImplementation` 切到 `BoundRoleId`，转执行业务。
_Avoid_: 提问 agent、对齐 agent

**临时对齐者（Temp Aligner Agent）**（**已删除，2026-08-24 管理者机制重构为主 agent 间委托后不再使用**）：
[管理者](../../Ams/src/CONTEXT-delegation.md)场景下 grill 对齐的驱动力——从管理者克隆的临时 agent（Role=GrillAlignerRole），与[临时父Agent](#临时父agenttemp-parent-agent)（规划者克隆）进行 grill 对齐产出需求文档，对齐完成后销毁（不切 Role、不执行业务，业务由管理者本体承接）。与 [Grill提问者Agent](#grill提问者agentgrill-questioner-agent) 的区别：后者是子 agent 本体（被委托者）以 GrillAlignerRole 启动、对齐后原地切业务 Role；前者是长期资源[管理者](../../Ams/src/CONTEXT-delegation.md)的临时克隆，用完即销毁，管理者本体不切 Role、不阻塞。
_Avoid_: Grill提问者Agent（管理者本体不可原地切 Role，需克隆）

**临时父Agent（Temp Parent Agent）**：
grill 对齐阶段从父 agent 克隆的临时 agent（Role=GrillAnswererRole）。接收[Grill提问者Agent](#grill提问者agentgrill-questioner-agent)的询问（子->父**单向**提问）。工具集：只读 Basic 工具 + [CONTEXT 包装工具](#context-包装工具context-wrapper-tool) + 文档工具 + "本轮回答完成"工具。回答方式：通过包装工具编辑[项目级 CONTEXT](#context目录context-directory) 下的领域 CONTEXT.md + 改[实现文档](#实现文档implementation-doc)（= 子的需求文档，[文档同一性](#文档同一性document-identity)）。创建/更新领域 CONTEXT 目录和 [CONTEXT-MAP](#context-map) 也通过包装工具完成。委托结束后统一销毁。
_Avoid_: 父代理、clone agent

**GrillAlignerRole**：
grill 模式对齐阶段子 agent 的 Role。只读 Basic 工具 + 询问工具 + KB 编辑工具，不含业务执行工具（防越权提前执行）。grill 模式下子 agent 创建时初始 Role = GrillAlignerRole（而非 BoundRoleId）。
_Avoid_: 对齐 Role（泛义）

**GrillAnswererRole**：
grill 模式临时 agent 的 Role（`AnswererRole` 扩展变体，加 KB 编辑工具）。代父处理子的询问 + 写需求文档（=父实现文档，委托绑定授权）。父全程阻塞不感知询问。
_Avoid_: AnswererRole（此名指普通询问-解答的 Role，不含 KB 编辑）

**验收者Agent（Grill Reviewer Agent）**：
grill 模式验收阶段的临时 Agent（Role=GrillReviewerRole），从父 agent 克隆。子 agent 通过 `SubmitReport` 提交成功类汇报后，委托后端拦截并触发验收者创建。验收者审查子 agent 提交的汇报全文（review-input）+ 完成产物：对照[需求文档](#需求文档requirement-doc)（grill 对齐阶段产出）检查验收标准、验证汇报真实性、对实现做代码 review。三层审查通过则调 `AcceptAndReport`（无参）原样确认子 agent 的汇报，不通过则调 `RejectWithFeedback` 返回反馈。验收者驱动验收循环（与对齐阶段子 agent 驱动形成控制方向反转）。**每次拦截独立克隆新验收者（从父 agent 深拷贝状态，无上一轮验收上下文），驳回（`RejectWithFeedback`）、验收确认（`AcceptAndReport`）或超时后均销毁，不复用**。不归档（临时 Agent，崩溃即丢失）。
_Avoid_: 临时父（此名专指对齐阶段的 GrillAnswererRole 克隆体）、验收agent（泛义）、审查者（偏向静态代码审查，不体现"对照需求文档验收"）

**管理者验收者（Manager Reviewer，Role=ManagerReviewerRole）**（**已删除，2026-08-24 由 [DelegationReviewerRole](#主-agent-间委托的-grillmain-agent-grill) 取代**）：
[管理者](../../Ams/src/CONTEXT-delegation.md) grill **异步验收**阶段的临时 Agent，从[规划者](../../Ams/src/CONTEXT-delegation.md)克隆。与[验收者Agent](#验收者agentgrill-reviewer-agent)（标准阻塞验收，Role=GrillReviewerRole）的区别：验收对象是[管理者](../../Ams/src/CONTEXT-delegation.md)（非执行者子 agent），且为异步——管理者 `SubmitReport` 立即返回 `{"review":"pending","submitted":true}` 不阻塞，验收者独立完成审查后：确认调 `AcceptManagerReport`（原样确认 + 注入规划者，管理者不终止），驳回调 `RejectManagerFeedback`（反馈异步注入管理者）。两者均无配对信号（不 await）。Role 独立于 GrillReviewerRole（后者 prompt 指向阻塞式 `AcceptAndReport`/`RejectWithFeedback`、依赖 ReviewSignal 配对），避免验收者误调阻塞式工具致验收永远无法完成（2026-08-23 修复）。不归档、不复用（每次汇报拦截独立克隆）。
_Avoid_: 验收者Agent（标准阻塞验收，调 AcceptAndReport/RejectWithFeedback）

**主 agent 间委托的 grill（Main-Agent Grill）**：
[主 agent 间委托](../CONTEXT-delegation.md)启用 grill 时的三段编排（2026-08-24 裁定模型乙）：**对齐** = 接收方主 agent **本体以自身角色**提问（不切 Role，对齐指令注入 + AskQuestion 条件可见），[临时父Agent](#临时父agenttemp-parent-agent)（委托者克隆）被问写需求文档；**验收**（异步）= 接收方 SubmitReport 立即返回 pending 不阻塞，委托者克隆质询、[受审汇报者](#受审汇报者defending-reporter)（汇报者克隆）在场答辩，验收方调确认/驳回工具退出（重做上限沿用 MaxReviewRounds=5）后销毁双方克隆。参考子 agent grill（GrillBackendSystem）与管理者 grill（ManagerGrillModule，已删除）既有实现。
_Avoid_: 管理者 grill（旧模型，验收无被审方在场）、子 agent grill（对齐方以 GrillAlignerRole 启动切 Role 的形态）

**受审汇报者（Defending Reporter）**：
主 agent 间委托的 grill **验收阶段**的汇报者克隆（2026-08-24 裁定）：目标主 agent 提交汇报时从其克隆（状态冻结），在场接受验收方（委托者克隆）质询--答辩/澄清汇报内容，验收结束销毁。与[验收者Agent](#验收者agentgrill-reviewer-agent)（独立审查、无被审方在场）的区别：被审方在场、有答辩交互。
_Avoid_: 验收者（方向相反--验收者是委托者克隆）、答辩 agent

**GrillReviewerRole**：
grill 模式验收阶段临时 Agent 的 Role。只读 Basic + 标准文件工具（读取需求文档/产物）+ `GetDelegationSchema`（读取委托 Schema）+ `AcceptAndReport`（通过并提交汇报）+ `RejectWithFeedback`（驳回反馈）。不含业务执行工具、不可发起委托。镜像 GrillAnswererRole 结构，差异在工具集和 PromptText。
_Avoid_: GrillAnswererRole（对齐阶段的解答 Role）、LppReviewRole（LPP 根 Agent 自检，非临时 Agent）

## 验收阶段

**对齐阶段 / 实现阶段 / 验收阶段（Alignment/Implementation/Review Phase）**：
grill 三阶段。对齐阶段子 agent 用 `GrillAlignerRole`（只读 Basic + 询问 + KB 编辑，无业务工具）；对齐完成后 `RoleSwitchSystem` 切到 `BoundRoleId`（业务 Role）进入实现阶段；实现阶段子 agent 完成业务后调 `SubmitReport` 提交汇报触发验收阶段（不新增 GrillPhase 枚举值，验收在 Implementation 阶段内进行）。验收阶段子 agent 仍为 BoundRoleId，Role 不变，工具集不变（成功类汇报被委托后端拦截，由 `SubmitReport` 自动触发验收）。
_Avoid_: 在单次 grill 内区分需求 grill/实现 grill 子阶段

**RequestCompletionReview（已移除）**：
原 grill 模式验收触发器（子 agent 侧显式请求验收工具），2026-08-02 重构中移除。验收触发改为：子 agent 直接调 `SubmitReport` 提交汇报，委托后端拦截成功类汇报并自动创建验收者（[验收者Agent](#验收者agentgrill-reviewer-agent)）。拦截后子 agent 阻塞等待验收结果：确认则子 agent 被 `LinkedCts.Cancel` 终止（验收者已原样确认汇报），驳回则反馈作为 ToolResult 内容返回（经 ToolExecutionSystem 写入对话历史，不投递 UserInputSignal--子 agent 阻塞中 FlowState!=Idle 会被拒绝）。达到 `MaxReviewRounds=5` 上限时直接提交 Failure 汇报。与对齐阶段的 `AskQuestion` 对称（子发起触发 -> 阻塞等待临时 agent 响应）。
_Avoid_: SubmitReport（此名指直接提交汇报，现在成功类提交即触发验收，不再"不经验收"）

**AcceptAndReport**：
验收者侧工具（无参），确认语义。验收者三层审查通过后，核对 review-input 区域汇报全文格式，再调此工具确认。工具内部读取子 agent GrillBackendModule 暂存的 PendingReport（子 agent 提交的原始汇报）-> 经子 agent 的 DelegationModule 定位父侧后端模块 -> `WriteReport`（100% 原样）+ `LinkedCts.Cancel`。验收者不可修改汇报内容（只能确认/驳回）。与对齐阶段的 `AnswerComplete` 对称（临时 agent 解除子阻塞），但额外携带汇报提交。
_Avoid_: SubmitReport（子 agent 侧直接提交，现在成功类提交被拦截触发验收）

**RejectWithFeedback**：
验收者侧工具，接收 `feedback`（驳回原因+修改建议）。验收者判定不通过时调用，`signal.TrySetResult(Rejected(feedback))` 后销毁自身（每轮独立克隆，下一轮 `SubmitReport` 拦截时重建新验收者）。子 agent `SubmitReport` 拦截（`TryInterceptReportAsync`）的 `await signal.Task` 返回后，将 feedback 作为 ToolResult 内容返回（经 ToolExecutionSystem 写入对话历史）。不投递 UserInputSignal（因子 agent 阻塞中 FlowState!=Idle 会被 RunFlowSystem 拒绝）。与对齐阶段的 `AnswerComplete` 对称（临时 agent 解除子阻塞），但携带驳回语义而非完成语义。
_Avoid_: AnswerComplete（对齐阶段工具，携带完成语义）

**验收阻塞信号模式（Review Blocking Signal）**：
grill 验收阶段的阻塞信号协议（与对齐阶段 AskQuestion/AnswerComplete 对称）。子 agent `SubmitReport` 拦截（`GrillBackendSystem.TryInterceptReportAsync`）创建 `TCS<ReviewResult>` 信号（ReviewResult = Accepted | Rejected(feedback)）-> 阻塞等待。验收者确认：`AcceptAndReport` -> 信号 TrySetResult(Accepted)。验收者驳回：`RejectWithFeedback` -> 信号 TrySetResult(Rejected(feedback))。子收到 Rejected 后解除阻塞，feedback 作为 ToolResult 内容返回。
_Avoid_: AskQuestion/AnswerComplete 阻塞信号模式（对齐阶段专用）

**MaxReviewRounds**：
验收轮次门控常量（`GrillDelegationModule.MaxReviewRounds=5`），与对齐阶段 `MaxGrillRounds=20` 并列。每次汇报拦截（`GrillBackendSystem.TryInterceptReportAsync`）递增 `ReviewRoundCount`，超过上限时直接经子 agent DelegationModule 定位父侧后端模块提交 Failure 汇报（标注"验收未通过，达到最大轮次"），不创建验收者。`ReviewRoundCount` 归档持久化。**读档唤醒重置（2026-08-21）**：`LoadAgentArchive` 唤醒（`ReactivateAsync`）时经 `GrillDelegationModule.ResetRoundCounters()` 将 `ReviewRoundCount` 与 `GrillRoundCount` 均归零（唤醒 = 重新执行 = 轮次重计），`Phase` 保持读档恢复值不动；崩溃读档恢复（`RestoreAsync`）不重置（续跑保留轮次）。

## 存储体系

**任务知识库统一存储（TKB Store）（已移除）**：
原 grill 模式下任务级独立 SQLite 存储服务，2026-07-27 重构中移除。需求/实现文档现由 [DocManagerModule](#docmanagermodule) 通过文件系统管理（`.ams-docs/` 目录）。CONTEXT 由文件系统维护（不变）。
_Avoid_: DocManagerModule（替代者，文件系统管理非数据库）

**CONTEXT文件（CONTEXT File）**：
grill 模式下术语/决策的持久化文件，自由 markdown 格式（照抄 grill-with-docs skill 的 `CONTEXT.md` 格式）。**项目级共享**--存放于[项目级 CONTEXT 目录](#context目录context-directory)下的领域子目录中，不与任何 agent 绑定。**读取使用标准文件工具**（`OpenFileWindow` 等），**编辑使用 [CONTEXT 包装工具](#context-包装工具context-wrapper-tool)**（`WriteContext`/`AppendContext`/`ReplaceInContext` 等文件级工具，限制路径到 `.ams/context/`）。文件按术语分节（`**术语**：定义 / _Avoid_: ...`），格式遵循 grill-with-docs skill 的 CONTEXT-FORMAT.md。
_Avoid_: TKB CONTEXT 条目（旧名）、结构化条目、"父写子读"模式、默认继承、标准文件工具直接编辑（编辑须走包装工具）

**CONTEXT术语节（CONTEXT Term Section）**：
CONTEXT.md 中的单个术语定义块（`**术语名**：定义 / _Avoid_: ...`）。agent 通过 [CONTEXT 包装工具](#context-包装工具context-wrapper-tool) 的文件级操作（`WriteContext`/`AppendContext`/`ReplaceInContext`）编辑 CONTEXT.md 全文，术语格式由提示词纪律维护（照抄 grill-with-docs skill 的 CONTEXT-FORMAT.md：定义精炼 1-2 句、标 _Avoid_ 避免词、只含项目特有术语）。工具不强制条目级 upsert/delete，agent 自行按格式组织。CONTEXT 只记录术语定义和决策摘要，不记录实现流程步骤或技术细节。CONTEXT 整体定位为**全局一致性提示与任务收敛辅助**：需求/实现文档承担[任务一致性](#任务一致性task-consistency)（子父对齐，详细计划），CONTEXT 提供全局背景（术语+决策）。
_Avoid_: 字段、键值对、需求文档摘要（CONTEXT 非文档缓存）、详细决策记录（应入需求/实现文档）、实现流程步骤（应入需求/实现文档）、技术细节（应入需求/实现文档）

**CONTEXT目录（CONTEXT Directory）**：
grill 模式下的项目级 CONTEXT 文件根目录，**扁平化组织**（不再与 agent 树同构）。物理路径为 `{workspaceRoot}/.ams/context/`（由 `OrangeApp.CreateMainAgent` 创建；TKB 数据库 `.ams/tkb/` 已随 TKB 存储移除）。目录结构：① `CONTEXT-MAP.md`--[项目级 CONTEXT-MAP](#context-map) 索引所有领域 CONTEXT ② 多个领域子目录（目录名 = 领域标题，如 `grill-mode/`、`delegation-system/`），每个子目录内一个 `CONTEXT.md`。领域子目录由 agent 通过标准文件工具自行创建（提示词引导），不由系统预创建。**与归档解耦**：CONTEXT 文件常驻磁盘，不随 agent 归档/读档。**无 per-agent 路径**：不再有 `KBConnectorModule.ContextDirectoryPath`（已移除），agent 通过 `{workspaceRoot}/.ams/context/` 直接访问。
_Avoid_: 工作目录、agent 工作空间、CONTEXT 归档（已解耦，不归档）

**CONTEXT-MAP**：
grill 模式下的**项目级索引文件**（`{workspaceRoot}/.ams/context/CONTEXT-MAP.md`），per-workspace 共享，跨主 agent 生命周期持久。列出所有领域 CONTEXT 目录的位置与核心关注（模仿 double-grill skill 的 `CONTEXT-MAP.md` 格式）。由 agent 通过标准文件工具维护（创建新领域目录时添加条目）。agent 每次工作时先读 CONTEXT-MAP，按相关性选取领域 CONTEXT 再读取。不再是 agent 树结构的映射。
_Avoid_: 上下文映射（泛义）

**CONTEXT-MAP 跨引用（已移除）**：
原 per-agent 模型下的跨分支引用机制（`AddContextCrossReference` 工具 + CONTEXT-MAP 跨引用 section）。项目级 CONTEXT-MAP 模型下不再需要--所有领域 CONTEXT 在同一个 MAP 中平铺索引，agent 按相关性自由选取，无跨引用概念。
_Avoid_: InheritContext（旧工具名）、context_extra_inheritance 表（已删除）、AddContextCrossReference（已移除）、跨引用 section（已移除）

## 权限与文档

**CONTEXT 包装工具（Context Wrapper Tool）**：
限制路径到 `.ams/context/` 的 CONTEXT 编辑工具集，保证有 CONTEXT 工具的 Role 只能编辑 CONTEXT 文件，不误编辑项目源码。照抄 grill-with-docs skill 的 CONTEXT-FORMAT.md 格式要求（提示词纪律，非工具强制）。**6 个文件级工具**（非条目级）：
- `WriteContext(dirName, content)`--全写 `.ams/context/{dirName}/CONTEXT.md`，目录不存在时懒创建
- `WriteContextMap(content)`--全写 `.ams/context/CONTEXT-MAP.md`，**仅 [PlannerPlanningRole](#项目规划者) 和 LppAftermathRole 可用**
- `AppendContext(dirName, content)`--追写 `.ams/context/{dirName}/CONTEXT.md`
- `AppendContextMap(content)`--追写 `.ams/context/CONTEXT-MAP.md`
- `ReplaceInContext(dirName, oldText, newText)`--补丁替换 `.ams/context/{dirName}/CONTEXT.md`
- `ReplaceInContextMap(oldText, newText)`--补丁替换 `.ams/context/CONTEXT-MAP.md`
`WriteContextMap` 仅 PlannerPlanningRole（项目规划者）和 LppAftermathRole（善后阶段）可用；其余 5 个工具所有有 CONTEXT 工具的 Role 均可用。
_Avoid_: 条目级 upsert/delete 工具（旧设计，已改为文件级）、标准文件工具直接编辑 CONTEXT（编辑须走包装工具）

**CONTEXT写权限（已移除）**：
原 per-agent 模型下的 `RoleDefinition.AllowContextWrite` 属性，控制 Role 是否有写入 CONTEXT.md 的权限。项目级模型下不再需要--[CONTEXT 包装工具](#context-包装工具context-wrapper-tool) 自带路径限制，取代写权限属性。

**双轨写入制（Dual-Track Write）**：
CONTEXT 走**项目级文件 + [包装工具](#context-包装工具context-wrapper-tool) + 提示词软限制**--agent 通过 `WriteContext`/`AppendContext`/`ReplaceInContext`/`WriteContextMap`/`AppendContextMap`/`ReplaceInContextMap` 编辑 `.ams/context/` 下的领域 CONTEXT.md 和 CONTEXT-MAP.md（工具限制路径），提示词指导 agent 何时读取 CONTEXT-MAP、何时创建/更新领域 CONTEXT；需求/实现文档走委托绑定写入授权（当前处理该委托 grill 询问的临时 agent 可写该委托绑定的文档，经 [DocManagerModule](#docmanagermodule) 文件系统存储）。两套写入规则正交。grill 对齐阶段：子 agent（GrillAlignerRole）和临时父（GrillAnswererRole）均通过包装工具编辑领域 CONTEXT；临时父同时改实现文档（= 子的需求文档）。
_Avoid_: 改父的 CONTEXT（项目级模型下无 per-agent 归属）、标准文件工具直接编辑 CONTEXT（编辑须走包装工具）

**任务一致性（Task Consistency）**：
子 agent 与父 agent 对委托需求理解的对齐状态，由[需求文档](#需求文档requirement-doc)/[实现文档](#实现文档implementation-doc)承担（[文档同一性](#文档同一性document-identity)）。需求/实现文档储存需求阐明--功能职责、约束、验收标准、已解决的歧义，是**需求阐明的主要载体**，帮 agent 理解任务需求并通过文档对齐保证父子一致性。技术实现细节和计划不进文档，由实现者在实现阶段自行制定。与[跨分支一致性](#跨分支一致性cross-branch-consistency)正交：前者维持委托链上下对齐（文档=需求阐明），后者维持不同分支间的轻量级参考（CONTEXT=背景）。
_Avoid_: 跨分支一致性（此名指不同分支间的 CONTEXT 辅助参考，非委托链对齐）

**跨分支一致性（Cross-Branch Consistency）**：
不同父 agent 的子 agent 之间（如堂兄弟 agent）的轻量级参考状态，由 [CONTEXT](#context文件context-file) 承担。CONTEXT 作为轻量级提示（如"做 UI 的 agent 需知其他 agent 负责的图片素材格式"），不承担主要信息通路（主要信息走[汇报](../../docs/context/agent-interaction/CONTEXT.md)）。项目级 [CONTEXT-MAP](#context-map) 模型下，所有领域 CONTEXT 在同一 MAP 中平铺索引，agent 按相关性自由选取，天然支持跨分支访问。与[任务一致性](#任务一致性task-consistency)正交。
_Avoid_: 任务一致性（此名指委托链对齐，非跨分支参考）、主要信息通路（CONTEXT 非主通路）

**委托绑定 ID（DelegationBindingId）（已移除）**：
原 grill 模式委托的唯一绑定标识（独立 GUID），用于关联 SQLite `documents.doc_id`。2026-07-27 重构中移除--文件系统下文档路径用 agent ID 定位（[DocManagerModule](#docmanagermodule)），不再需要 DelegationBindingId。
_Avoid_: 委托 ID（歧义--DelegationModule 已有 childAgentId）

**需求文档（Requirement Doc）**：
agent 作为子时，与所接收委托绑定的**需求阐明文档**，1 份。记录需求阐明--功能职责、约束、验收标准、已解决的歧义，是父子 agent 对齐需求理解的主要载体（[任务一致性](#任务一致性task-consistency)）。**文档结构**：按需求的逻辑结构组织，grill 中先阐明主层需求，然后下降检查完整性。**grill 融合**：grill 过程中文档同时包含已阐明需求和未决问题，子 agent 通过提问驱动文档演进，临时父逐轮写入问题原文 + 回复 + 备选方案 + 拒绝原因，未决问题解决后文档自然演变为完整需求阐明文档。技术实现细节和计划不进文档，由实现者在实现阶段自行制定。由临时父在 grill 对齐过程中逐轮写入（[文档同一性](#文档同一性document-identity)），子 agent 通过提问驱动写入并读取验证。
_Avoid_: 任务描述（此名专指 `FormattedDelegation`）、精简摘要、实现计划（不进文档，由实现者自行制定）、独立的 grill 计划文件（已融合进需求文档）

**实现文档（Implementation Doc）**：
agent 作为父时，每个发起委托绑定的**需求阐明文档**，N 份。与子的需求文档同一份（[文档同一性](#文档同一性document-identity)）。记录需求阐明--功能职责、约束、验收标准、已解决的歧义，通过文档对齐保证父子 agent 对需求理解的一致性。技术实现细节和计划不进文档，由实现者在实现阶段自行制定。
_Avoid_: 精简摘要、实现计划（不进文档，由实现者自行制定）

**文档同一性（Document Identity）**：
父的实现文档 = 子的需求文档，同一物理文档两端视角。父写自己的实现文档 = 写子的需求文档（同一份），非 push-down。消解 F2 写竞争。
_Avoid_: 文档共享（泛义）

**需求转向（Requirement Pivot）**：
grill 过程中临时父判断原需求存在问题（逻辑缺陷、更优方案浮现等）时，可全面重写需求文档以转向新方向。转向后子 agent 需重新读取文档并对齐新方向。需求转向不是局部修改，而是文档级别的重构。
_Avoid_: 需求变更（泛义）、需求微调（此名指局部修改）

## 注入与可见性

**默认注入（Default Injection）**：
agent 默认注入 = 文档位置提示（[DocManagerModule](#docmanagermodule) Build() 注入到 `doc-location` section，包含路径+导航指引）。**文档全文不自动注入**（默认注入容易误导 agent）--agent 根据位置提示自行用标准文件工具（`OpenFileWindow`）读取文档。**CONTEXT 不自动注入**--agent 需自行通过 `OpenFileWindow` 读取 [CONTEXT-MAP](#context-map)，按相关性选取领域 CONTEXT 再读取（提示词引导）。
_Avoid_: 上下文继承（泛义）、CONTEXT 自动注入（已移除）、文档全文注入（已改为位置提示）

**CONTEXT可见性模型（Context Visibility）**：
项目级 CONTEXT-MAP 模型下的可见性为**提示词驱动 + 包装工具约束**：
- **读取**：agent 通过标准文件工具（`OpenFileWindow`/`ListDirectory`/`SearchFiles`/`SearchContent`）读取 CONTEXT-MAP 和领域 CONTEXT.md。提示词指导 agent 先读 CONTEXT-MAP，按条目描述判断相关性，只读相关领域 CONTEXT
- **编辑**：agent 通过 [CONTEXT 包装工具](#context-包装工具context-wrapper-tool)（`WriteContext`/`AppendContext`/`ReplaceInContext`/`WriteContextMap`/`AppendContextMap`/`ReplaceInContextMap`）编辑 CONTEXT.md 和 CONTEXT-MAP.md，工具限制路径到 `.ams/context/`，保证不误编辑项目文件
- 无"自有/父级/跨引用"三来源区分，无自动注入，无可见性系统约束
_Avoid_: 三来源模型（已废弃）、代际划分、自动注入（已移除）、标准文件工具直接编辑 CONTEXT（编辑须走包装工具）

**注入窗口化硬兜底（Injection Windowing）**：
文档默认注入有体积上限，超长时窗口化（类比 `FileWindowModule`，详情走工具）。F3 防 agent 被散文淹没的机制层硬兜底，不依赖格式纪律。
_Avoid_: 文档截断（泛义）

## 流程与模块

**对齐阶段 / 实现阶段（Alignment/Implementation Phase）**：
grill 两阶段。对齐阶段子 agent 用 `GrillAlignerRole`（只读 Basic + 询问 + KB 编辑，无业务工具）；对齐完成后 `RoleSwitchSystem` 切到 `BoundRoleId`（业务 Role）进入实现阶段。单次 grill 不分子阶段--AMS 中每次 grill 本质都是委托者与执行者间的需求对齐。需求 grill/实现 grill 是视角维度（agent 与父的 grill = 自己的实现 grill；agent 克隆与子的 grill = 自己的实现 grill），非同一 grill 内的阶段划分。
_Avoid_: 在单次 grill 内区分需求 grill/实现 grill 子阶段

**客观守门（Objective Gatekeeping）**：
对齐完成切 Role 前，框架检查客观条件（需求文档非空 + 无 pending 询问），不满足则拒绝切换。对齐完成由子 agent 自己判定（k1），父不介入。语义质量靠 GrillAlignerRole 提示词纪律（软约束）+ 客观守门兜底。验收阶段无客观守门--子 agent 自主判定业务完成后调 `SubmitReport` 提交汇报触发验收。
_Avoid_: 对齐验证（泛义）

**级别下降（Level Descent）**：
grill 提问从 [主层](../CONTEXT-delegation.md) 开始，主层决策点全部解决后下降到下一层的过程。下降由 [Grill提问者Agent](#grill提问者agentgrill-questioner-agent) 自行判定（当前层决策完成即下降），不需 [临时父Agent](#临时父agenttemp-parent-agent) 确认。允许触及：当下层决策影响当前层时可跨层提问，但需标注原因。预算分配：主层优先，下降后剩余预算递减。级别字段缺省时无下降机制（回退当前行为）。
_Avoid_: 层级切换（非机械切换，是自然下降）、强制下降（由 aligner 自主判定）

**对抗性 grill（Adversarial Grill）**：
grill 双方应对彼此的问题和答案保持批判性审视，而非默认对齐。提示词用"只要找到问题就重复 grill"而非"重复 grill 确保对齐"--前者驱动 agent 主动寻找不一致，后者导致 agent 倾向于默认已对齐。子 agent 应对抗性审视父 agent 写入文档的回答，父 agent 应对抗性审视子 agent 的提问是否覆盖关键需求点。
_Avoid_: 共识导向 grill（此名指默认对齐的 grill 心态）、确保对齐（此表述导致默认对齐倾向）

**grill 提问格式（Grill Question Format）**：
子 agent 每次列出 1 个主要问题 + 附带子问题，**不给选项**。临时父将问题原文记入需求文档，然后写自己的回复，以及考虑过的其他选项和不选它们的原因。与 double-grill skill 的"给推荐选项"模式不同--AMS grill 不预设选项，由父 agent 自由作答并记录决策过程。
_Avoid_: 给选项（double-grill skill 模式，AMS 不用）、多选题式提问

**KB 连接器（KBConnectorModule）（已移除）**：
原 grill 模式 agent 持有的文档连接器模块，2026-07-27 重构中移除。职责由 [DocManagerModule](#docmanagermodule) 替代：IContextContributor（注入位置提示）+ 目录管理 + 注册表维护。
_Avoid_: DocManagerModule（替代者，文件系统管理+位置提示注入，非 SQLite 连接器）

**DocManagerModule**：
grill 模式下所有 grill agent 持有的普通模块 + `IContextContributor(140)`，管理需求/实现文档的文件系统存储与注册表，注入文档位置提示（而非全文）。主 agent 持有"管理"职责（根目录创建 `.ams-docs/{mainAgentId}/`、注册表 `registry.md`+`registry.json` 初始化），子 agent/临时父持有"注入"职责（位置提示）。文档目录镜像 agent 树（子目录放在父目录里），目录名用 agent ID，文件名固定 `需求文档.md`。标题同步：主 agent Build() 时递归扫描后代目录、同步标题 + 补注册缺失条目 + [未撰写](#未撰写占位标题unwritten-placeholder-title)空壳自愈（2026-08-16 裁定，原"标题惰性同步仅自身 Build()"改为主 agent 递归自愈）；子 agent/临时父仅同步自身。3 个工厂方法：`CreateForMainAgent`/`CreateForChildAgent`/`CreateForTempParent`。替代原 [KB 连接器](#kb-连接器kbconnectormodule已移除) + [TKB Store](#任务知识库统一存储tkb-store已移除) + TaskKBRefModule（2026-07-27 重构）。
_Avoid_: KBConnectorModule（已移除的前身，SQLite 连接器）、TaskKBStore（已移除的 SQLite 存储）

**未撰写（占位标题）（Unwritten Placeholder Title）**：
子 agent 创建时需求文档尚未撰写，文档首行 `# 未撰写`、注册表标题"未撰写"的占位状态（2026-08-16 裁定，原"待定"改称，语义更精确：agent 从未写文档）。**空壳文档** = 内容仅含占位标题（`# 未撰写` 或旧 `# 待定`）的[需求文档](#需求文档requirement-doc)。主 agent 递归扫描时识别空壳文档，保持标题"未撰写"并将旧 `# 待定` 首行改写为 `# 未撰写`。**不是有效标题**--`Build()` 注入位置提示时对"未撰写"不显示标题（与原"待定"隐藏逻辑一致）。
_Avoid_: 待定（旧名，歧义：暗示将来会确定，而实际是"从未撰写"）

**CONTEXT 提示词模块（ContextPromptModule）**：
储存所有 CONTEXT 相关提示词的普通模块 + `IContextContributor`，防止污染不使用 CONTEXT 的功能。注入内容包含：① CONTEXT-MAP 位置与读取方式（标准文件工具）② 领域 CONTEXT 选取纪律（读 MAP -> 判相关性 -> 读相关 CONTEXT）③ CONTEXT.md 编辑方式（6 个[包装工具](#context-包装工具context-wrapper-tool)）④ CONTEXT.md 格式规范（照抄 grill-with-docs skill 的 CONTEXT-FORMAT.md：术语分节、_Avoid_ 标记、定义精炼、只含项目特有术语）⑤ CONTEXT-MAP 格式（`## Contexts` 列表）⑥ 规划阶段特例（PlannerPlanningRole 维护 CONTEXT-MAP 作为规划的一部分，允许先写领域标题后续填充）。**注册条件**：agent 的 Role 白名单包含 CONTEXT 工具时注册（不限于 grill 模式--ProjectPlanner 的各阶段 Role 也有 CONTEXT 工具，同样需注入提示词）。不使用 CONTEXT 工具的 Role（如 GeneralBusinessRole）不注册，提示词不出现。
_Avoid_: CONTEXT 工具模块（此模块仅含提示词，不含工具实现）、KB 连接器（文档连接器，与 CONTEXT 提示词正交）

**grill 委托模块（GrillDelegationModule）**：
grill 模式子 agent 持有的普通模块，记录委托的阶段状态。字段：`BoundRoleId`（实现阶段 Role，来自委托定义）+ `Phase`（Alignment/Implementation）+ `DelegationBindingId`（独立 GUID，关联需求/实现文档）。`SwitchToImplementation` 时更新 Phase，读档恢复时按 Phase 决定初始 Role。
_Avoid_: 委托阶段模块（泛义）

**GrillBackend（grill 委托后端）**：
grill 模式下独立委托后端类型，与 SubAgentBackend/InternalDelegationBackend 并列。后端三件套：`GrillBackendDefinition`（`BackendDefinition` 子类）+ `GrillBackendModule`（`DelegationBackendModule` 子类）+ `GrillBackendSystem`（`IDelegationBackendSystem` 实现）。**由其他委托后端嵌套调用**：原委托后端（如 SubAgentBackend，外层）检测 grill 模式启用时，嵌套调用 GrillBackend（内层）处理对齐阶段（临时父创建 + 子/临时父轮流 + 切 Role 触发）；对齐完成后 GrillBackend 返回控制权，原后端继续业务阶段（子 agent 执行业务 + 等待汇报 + 归档）。参照[嵌套委托](../CONTEXT-delegation.md)语义：嵌套后端不经 DelegationHandlerModule，由发起后端自管，注册到发起后端所在 agent 容器，存档/生命周期由发起后端负责。`GrillBackendSystem.ExecuteAsync` 编排对齐阶段：创建临时父（GrillAnswererRole）+ 子（GrillAlignerRole）轮流 + 客观守门 + 触发子切 BoundRoleId。
_Avoid_: SubAgentBackend 分支（grill 是独立后端非分支）、GrillBackend 内部复用 SubAgentBackend（方向相反，GrillBackend 被外层调用）

**临时 agent 中止策略（Temp Agent Abort Policy）**：
临时 agent（[临时父Agent](#临时父agenttemp-parent-agent) + [验收者Agent](#验收者agentreviewer-agent)）不允许用户直接中止：UI 树中仍显示为根节点但**永不显示中断按钮**（`IsTempAgent` 标记驱动 `CanInterrupt` 排除），桥接 `Interrupt` 门户对临时 agent 直接拒绝（避免错误软取消主 agent）。临时 agent 生命周期绑定生成者（grill 子 agent）：子 agent 中止（用户中断/超时/异常/验收通过 Cancel）时，`SubAgentBackendSystem` 中止路径在归档前显式调用 `GrillBackendSystem.Abort()` 销毁临时父+验收者+取消信号（幂等兜底，不依赖工具取消传播）。
_Avoid_: 直接中止临时 agent（应随生成者子 agent 自动销毁）、依赖工具取消传播间接销毁（有 catch Exception 残留盲区）

**运行信号判定（Running Signal）**：
UI 判断 agent 是否运行的信号来自树快照（`AgentTreeChangedSignal`）。树刷新时机：发送请求时（`AvaloniaBridgeModule.Submit` 后立即刷新）+ 流式开始时（`StreamStartedEvent` 分支读流前刷新），而非第一次完整接受后（流读完/ReplyReady）。保证中断按钮在请求/流式输出期间立即可用。
_Avoid_: 依赖 FlowEvent 到达后才刷新树（UserInputSignal 处理不发 FlowEvent，导致整个 LLM 请求期间树不刷新、中断失效）

**会话错误显示（Conversation Error Display）**：
`ErrorSignal` 添加的错误条目可能被紧随其后的 `FlowIdleSignal → RefreshCurrentAgent → HistoryLoadedSignal → LoadHistory`（`Items.Clear` 重建）清掉——内核 `ConversationModule` 不记录错误，重建后错误条目消失，表现为"报错信息不弹"。修复：`LoadHistory` 保留已有 `ChatKind.Error` 条目并追加到末尾（错误可见，直到切换 agent 清空会话）。错误只对当前选中 agent（`_currentAgentId`）显示。
_Avoid_: 依赖 LoadHistory 全量重建而丢错误、依赖内核历史记录错误（会话模型不记录错误条目）

**唤醒路径 UI 更新（Wake-up UI Update）**：
唤醒（`LoadAgentArchive` → `ReactivateAsync`）读档重建子 agent 后 UI 三修复：① `BuildAgentFromArchive` 反序列化完成后补 `AgentRegistry.RequestTreeRefresh()`（修正 Agent 构造末尾注册早于 Role 恢复导致的 role 空壳快照）；② `AgentFlowModule.ReadArchive` **不重建** `_eventBlock`（桥接层/DelegationFlowMonitor 在 Agent 注册时已链接原实例，重建会致读档后 FlowEvent 全丢——事件断链）；③ `ExecuteOnExistingAsync` 启动后补 `AgentRegistry.RequestTreeRefresh()`（唤醒后立即显示 Active，中断可用）。
_Avoid_: 依赖 FlowEvent 到达刷新唤醒后的树（非流式请求期间无事件）、读档重建 `_eventBlock`（断链，历史/状态永不更新）

## 通信通道

**KB-window（第 4 通道）**：
KB 统一存储访问构成委托/汇报/询问-解答之外的**第 4 条跨 agent 显式通道**。此通道定位为**轻量级辅助提示通道**（[跨分支一致性](#跨分支一致性cross-branch-consistency)），非主要信息通路--主要信息内容走[汇报](../../docs/context/agent-interaction/CONTEXT.md)，需求/实现文档承担[任务一致性](#任务一致性task-consistency)。
_Avoid_: 知识库协议（泛义）、把 CONTEXT 当主要信息通路
