# 委托与交互体系术语表

委托后端、委托工具集、内部委托、询问-解答协议、通用 Role 可见性等委托相关机制的核心术语定义。承接核心架构中的框架级定义，细化运行时委托体系。

## 责任模型（Responsibility Model）

**责任模型**：
AMS 的三类 agent 责任划分（2026-08-21 敲定）：[规划者](#规划者planner)、[管理者](#管理者manager)、[执行者](#执行者executor)。规划者与用户对齐需求并移交管理者；管理者与工作区绑定、维护功能面文档、拆分步骤委托执行者；执行者只与管理者双向交互。职责上逐层下沉：规划者（对齐需求）→ 管理者（统筹功能面）→ 执行者（落地实现）。
> **弃用与重构说明（2026-08-23 弃用，2026-08-24 重构为主 agent 间委托）**：管理者模型未达预期，2026-08-23 已弃用（规划者恢复直接委托业务角色：写代码→CodeImplementation、文件级/类级→ProjectPlanning、测试→TestProjectPlanning）；管理者相关工具（`ListCodeFacetManagers`/`LoadCodeFacetManager`）已从规划者白名单移除。2026-08-24 全面重构为[主 agent 间委托](#主-agent-间委托main-agent-delegation)：管理者专用基础设施（`ManagerRegistry`/`ManagerDelegationService`/`ManagerGrillModule`/`ManagerBackendDefinition`/`ManagerReviewerRole`）已**删除**；`CodeFacetManagerRole` **常规 AT 化**（IsEntryRole=true，可经 UI 新建作为主 agent，`CodeFacetManager` 已加回 AdapterRole 白名单）。以下 [管理者](#管理者manager)/[代码功能管理者](#代码功能管理者code-facet-manager)/[管理者委托](#管理者委托manager-delegation) 条目为历史定义，不作现行机制引用。
_Avoid_: 层级、角色体系（"责任"是领域概念，与 Role/委托类型正交）

**规划者（Planner）**：
三类责任的顶层，直接与用户打交道、对齐需求并把阐明的需求移交业务角色（CodeImplementation/ProjectPlanning/TestProjectPlanning 等）的 agent 责任类别。只获取信息和发起委托，无业务执行工具。**多种形态**：[循环项目规划者（LPP）](#循环项目规划者loop-project-plannerlpp)（重量级根 Agent）、[AdapterRole](../../docs/context/role-instances/CONTEXT.md)（轻量级默认入口）、[ProjectPlanning](#projectplanningdelegation)（项目规划者）、[TestProjectPlanning](#testprojectplanningdelegation)（测试项目规划者）。**四者平级，均作为主 agent（根 Agent）**——规划者之间不嵌套委托，各自直接发起业务委托（2026-08-21 裁定，管理者移交已弃用——见责任模型弃用说明）。ProjectPlanning/TestProjectPlanning 已可作为主 agent（UI 可选），本次移除其**被委托权限**（不再作为委托类型被其他规划者发起），纯粹化为主 agent 形态。
_Avoid_: 仅指 LPP（规划者是责任类别，LPP 只是其一形态）、规划者委托（管理者委托才是规划者发起的移交委托）

**管理者（Manager，已弃用 2026-08-23）**：
三类责任的中层，与工作区绑定、维护项目一个 [功能面](#功能面functional-facet) 文档的 agent 责任类别。同样只获取信息和发起委托。规划者对齐需求后，据此选择读档已有管理者（规格高度重叠且负担较轻）或新建管理者（规格对齐性不好或上下文负担过重需 [功能面拆分](#功能面拆分facet-split)）。管理者接收规划者移交的功能面需求，拆分为步骤委托 [执行者](#执行者executor)。_（框架特别托管、接受多委托等细节 grill 中，术语待补）_
_Avoid_: 规划者（管理者不直接对用户）、目录级规划者

**功能面（Functional Facet）**：
项目内按功能域划分的稳定单元（如"用户认证""订单系统""支付"）。一个功能面长期对应一个 [管理者](#管理者manager)，管理者维护该功能面的文档 + 委托记录，跨任务持久复用。粒度介于文件级与项目级之间，对应既有 [任务颗粒度级别](#任务颗粒度级别task-granularity-level) 的"类/功能流程级"及以上的稳定域划分。
_Avoid_: 需求范围（功能面是长期稳定域，需求是单次任务范围）、模块（代码组织概念，功能面是责任划分概念）

**功能面拆分（Facet Split）**：
功能面的代码与文档膨胀到超过单个 [管理者](#管理者manager) 的上下文负担上限时，规划者将该功能面拆分为多个更细的功能面——提交委托生成责任更细的新管理者，旧管理者不再使用（归档弃用）。
_Avoid_: 重新划分（功能面拆分是旧管理者退役 + 新管理者承接，非原地调整）

**代码功能管理者（Code Facet Manager，已弃用 2026-08-23）**：
本次重构实现的唯一 [管理者](#管理者manager) 形态——维护**代码功能面**的管理者。规划者（LPP/AdapterRole/ProjectPlanning/TestProjectPlanning）平级地向其提交 [管理者委托](#管理者委托manager-delegation)，它把代码功能面需求拆为步骤委托 [执行者](#执行者executor)。"负责测试的管理者"等其它形态留待后续扩展。落地命名：RoleId=`CodeFacetManagerRole`，委托 TypeId=`CodeFacetManagerDelegation`。
_Avoid_: 测试管理者（后续形态，本次不实现）

**管理者委托（Manager Delegation，已弃用 2026-08-23）**：
规划者向 [管理者](#管理者manager) 移交功能面需求的委托类型。TypeId=`CodeFacetManagerDelegation`（本次仅代码功能面），绑定 `CodeFacetManagerRole`。规划者经 `SubmitDelegation` 新建管理者（无匹配时）或经 `LoadCodeFacetManager` 读档复用（inject 委托）。管理者接受多委托，完成功能面任务后经 `SubmitReport`（归属委托参数）路由回发起委托的规划者。
_Avoid_: 规划者委托（管理者委托才是规划者发起的移交委托，规划者本身不是委托类型）

**执行者（Executor）**：
三类责任的底层，落地的代码类委托统称，**严格限定为三个**：[代码分析者](#代码分析者code-analyzer)（CodeAnalysisDelegation）、CodeImplementation（代码实现）、[代码搜索者](#代码搜索者code-searcher)（CodeSearchDelegation）。由 [规划者](#规划者planner) 直接委托（管理者已弃用——见责任模型弃用说明），不直接对用户、不读档。执行者之间的嵌套委托（如代码分析者委托代码搜索者）**保留**——"不直接对用户"仅指执行者不直接对用户、不跨层读档。
_Avoid_: 泛指所有落地委托（目录操作/联网研究是通用委托，非执行者）

**通用委托（General-Purpose Delegation）**：
不属于三类责任的工具性委托，由规划者发起（管理者已弃用——见责任模型弃用说明）。含 [DirectoryOperation](#)（目录/文件批处理）、[WebResearch](#)（联网研究）与 [WebSummary](#)（网页总结）。它们不承担"对齐需求/统筹功能面/落地实现"的任一责任，只是上层责任公用的工具性委托。
_Avoid_: 执行者（通用委托非代码类落地）、基础工具（通用委托是委托类型，非单个工具）

**主 agent 间委托（Main-Agent Delegation）**：
跨 AT 的委托投递通道（2026-08-24 裁定，替代弃用的管理者委托模型）：发起方主 agent 把委托类型作为消息契约投给目标主 agent（三态寻址：活跃实例 / 归档实例自动激活 / 新建声明入口角色），委托槽写入目标方[委托模块](#委托模块delegationmodule)，经 SubmitSystemInput 触发；句柄为发起方受理确认，汇报经事件路由回发起方异步注入。此通道中委托类型与目标角色**解耦**（委托类型 = 表单 + 汇报 schema + 工作流程的消息契约，目标主 agent 以自身角色能力执行）；委托槽内容注入上下文[中间区](../Context/CONTEXT.md)（不参与前缀缓存）。
_Avoid_: 管理者委托（已弃用旧模型，绑定角色 + 框架托管）、跨 AT 读档（不同概念）

## 委托后端体系

**委托后端（Delegation Backend）**：
委托中间过程的执行者，接管控制权、按序执行操作、归还控制权。可插拔编排策略，"创建子 Agent"是其一种实现（SubAgentBackend）。委托起点（提交委托）与终点（提交汇报）不变，中间过程由委托后端全权负责。详见 ADR 0032。
_重构中_：委托后端由"附着于 agent 的模块（DelegationBackendModule + 专属 System）"改为**任务级服务**——由 [agent 任务](../../Ams/src/Handles/CONTEXT.md)（AT）持有、由句柄控制；**每委托一个服务实例**，持该委托执行状态（含 TCS/控制状态，句柄瘦身）+ 负责具体读档/存档逻辑；其"接收委托表单 → 编排 → 返回汇报表单"职责拆分，部分移交句柄与 [DelegationHandlerModule](#delegationhandlermodule)。
落地类（I1 裁定）：接口 `IDelegationService`（方法 = 原 `IDelegationBackendSystem` 5 个）+ 抽象基类 `DelegationService`（不实现 `ISystem`，持发起 agent 引用 + 委托执行状态）+ `SubAgentDelegationService` / `PhasedPlanningDelegationService`（继承）。

**委托后端模块（DelegationBackendModule）**：
第五分类模块，abstract 基类 `DelegationBackendModule : BackendModuleBase`，实现 `IContextContributor`（→ `"delegation"` section，HasReport 时注入汇报：有 ToolCallId 时定位注入到 conversation section 对应工具调用记录之后；无 ToolCallId 时回退 delegation section）+ `IToolVisibilityContributor`（唤醒门控）。承担执行状态+汇报数据+唤醒门控全职责（合并原 `ReportModule`）。子类继承并实现特有字段：`SubAgentBackendModule`（持 `ChildAgentId`/`LinkedCts`），`GrillBackendModule`（持 `TempParentAgent`/`CurrentAnswerSignal`，不归档，V2 单临时父跨多轮）。`IDelegationBackendSystem` 接口定义后端专属 System 的公共契约（`ExecuteAsync`/`Abort`/`Archive`/`ReactivateAsync`/`RestoreAsync`）。委托后端基类定义存档/读档方法，在基类完成归档链构建。`DelegationBackendFactory`（app 级单例类）提供通用后端创建方法，agent 发起路径经 `DelegationHandlerModule.CreateBackend` 复用。

**DelegationHandlerModule**：
父 Agent 侧框架模块（必填），口语别名"委托句柄模块"（2026-08-16 术语裁定：用户语境中的"委托句柄模块"即此门户）。从"委托后端管理容器 + 工厂入口"改为**门户**——句柄列表（二态：句柄引用 ∪ 句柄元数据）**从 [agent 任务](../../Ams/src/Handles/CONTEXT.md) 获取引用**，作为句柄 / 句柄元数据 / 子 agent 向父 agent 暴露的门户，并负责传递子 agent 运行结果（如汇报）到父 agent 上下文。保留**委托发起门户**职责（协调句柄申请 + 委托后端服务创建 + 归档管理器登记元数据），但不再持有后端字典。原持后端字典（`_backends`/`_byChildAgentId`/`_byChildArchiveId`）随委托后端搬家而移除。
_修复中（2026-08-16）_：服务类委托（SubAgent/McpEnhanced/PhasedPlanning 等）不再注册为模块后，"贡献汇报 + 贡献句柄元数据"职责须由本门户补回——实现 `IContextContributor`，向父 agent 上下文注入服务类子 agent 的汇报（`ContextInjectionEntry` tag="delegation-report"，HasReport 门控）与句柄元数据（子句柄列表，供父 agent 读档定位子 agent）。
_Avoid_: 委托后端管理容器（旧职责）

**委托作用（Delegation Purpose）**：
子句柄上标记其作用/用途的元数据——实例级用途描述（自由字符串，区别于 [委托类型](../../Ams/src/CONTEXT-delegation.md) 的类型级协议）。父 agent 经 `SubmitDelegation` 声明，记录进句柄元数据；**对子 agent 不可见**（不注入子 agent 上下文），仅作为句柄元数据的一部分，供其他 agent 经 [AT 归档快照](../../Ams/src/CONTEXT-archive.md) 理解委托作用、识别可复用子 agent。可空，空则回退用委托类型展示。
_Avoid_: 委托用途、子 agent 角色、委托类型（类型级协议，勿混）

**克隆 agent（Clone Agent）**：
复制自己直属已归档子 agent 而生成的 agent（`LoadAgentArchive` 唤醒，replace/inject 注入内容）——纳入本 AT 句柄树、正常归档，初始状态从被复制的归档恢复。_[读档模型退化 2026-08-21]_ 原"外来克隆"（跨 AT 克隆其他 AT 归档里的 agent）已随跨 AT 读档移除，克隆 agent 仅存本 AT 直属克隆一种形态。
_Avoid_: 临时 agent（不归档的短命 agent，非从归档复制）

**委托句柄（DelegationHandle）**：
委托的运行时控制接口，委托本质的具象化。持返回汇报的 `TaskCompletionSource<Report>`（发起者 await 获取汇报）+ 中断/归档回调（发起者传达控制信号）+ `DelegationId`（标识）。流程归句柄管--句柄是控制权的具象化。`SetReport` 由后端 System 调用（internal），发起者只能 await `ReportTask`。句柄独立于后端模块（经回调通讯），运行时对象不存档（读档重建）。详见 ADR 0032。

**Report 组合体（Report）**：
委托执行结果的语义产物，`Report(ReportTypeId, ReportJson)`。委托必须且只能返回一个 Report。`reportTypeId` 取代原 `ReportStatus` 枚举（已删除）。后端根据执行结果自决汇报类型（从专有汇报+通用汇报中选择）。通用汇报常驻（Failure/Impossible/CapabilityGap），所有委托类型自动可用。

**汇报内容状态（ReportContentState）**：
委托后端模块的汇报内容状态标记，三态枚举：`None`（完整汇报原文）/ `Deleted`（内容已删除，Build 只注入元信息标记）/ `Overwritten`（内容已被覆盖为摘要，Build 注入覆盖后内容）。由父 Agent 端 CompressionRole 经压缩工具修改，供 `DelegationBackendModule.Build()` 选择注入分支。替代原 `IsReportContentDeleted` bool。归档/读档持久化。DeleteReportContent（→Deleted）与 OverwriteReportContent（→Overwritten）互斥。

**委托工作流程（Delegation Workflow）**：
委托定义的**稳定**工作流程提示词文本（`DelegationDefinition.WorkflowPrompt`，可选，可经 `WorkflowPromptFragmentId` 从提示词片段填充）。描述子 agent 执行该委托类型的标准工作流程（如 WebResearch 的 7 步流程），与 Role 的 PromptText（身份/职责）互补——同类型委托每次执行流程相同，内容稳定。经 [DelegationFormatter](#delegationformatter) 嵌入 `FormattedDelegation`，由 [委托模块](#委托模块delegationmodule) 注入 `goal` section（随委托内容一同注入）。上下文排列优化的目标之一：该稳定内容前置，避免被变化内容（委托内容/对话历史）阻断前缀缓存。
_Avoid_: 委托内容（`DelegationJson`，每次委托变化的实例任务）、Role 提示词（身份/职责）

**委托模块（DelegationModule）**：
子 Agent 侧普通模块，委托运行时数据容器。持有格式化后的委托任务描述（`FormattedDelegation`）、子 Agent 终止开关（`LinkedCts`）、委托唯一标识（`DelegationId`，创建子 agent 时注入）、父 Agent Id（`ParentAgentId`，持久化 Guid，非运行时引用）。由委托后端服务在创建子 Agent 时注入。实现 `IContextContributor`（→ `"goal"` section，贡献委托内容+汇报引导）+ `IToolVisibilityContributor`（贡献 `SubmitInquiry`，询问-解答协议存放处）。
_[读档重审 2026-08-22]_ 汇报数据（`ReportTypeId`/`ReportJson`/`HasReport`）**降级为运行时字段**（子 agent 汇报时写入、用于流程终止判定与服务读汇报），**归档不再序列化**；汇报权威上移到父侧 [句柄元数据](../../Ams/src/Handles/CONTEXT.md) 的汇报列表（追加式不覆盖，多条汇报构成历史链）。
_重构中_：删除旧 `ParentDelegationHandler` 运行时引用（父侧 `DelegationHandlerModule` 引用）及读档反查逻辑——`SubmitReport` 改为写**自己的** `DelegationModule` 汇报数据（不再经父侧 `DelegationBackendModule`）；`DelegationId` 下沉自持；`ParentAgentId` 仅持久化 Guid。子 agent 与父 agent 运行时引用彻底解耦。

**嵌套委托（Nested Delegation）**：
委托后端 System 执行过程中发起的子委托。不经 `DelegationHandlerModule`（不在 agent 处记录），由发起后端自管（直接创建后端模块+裸句柄，`await` 裸句柄）。嵌套层级不限制。嵌套后端注册到发起后端 System 所在 agent 容器。存档/生命周期由发起后端 System 负责（递归归档链）。

**通用委托后端（SubAgentBackendSystem）**：
子 Agent 后端，兼容旧路径。执行流程：接收委托→创建子 Agent（强制注入 DelegationModule）→启动子 RunAsync→`await` 子 RunAsync（LinkedCts 控流）→读汇报→归档子 Agent→`handle.SetReport`。保留原 `RunDelegationLoopAsync` 的委托驱动循环（双等待：`childRunTask`/`FlowIdle`，询问等待源已移除）。grill 逻辑移除引用（源码保留便于后续参考）。详见 ADR 0032。

**超时保护（Timeout Protection）**：
子 Agent 委托的超时处理机制（阶段6 重构后）。委托超时计时自持于子 agent 的 [AgentFlowModule](../Systems/CONTEXT.md)（委托启动时经 `DelegationModule.Timeout` 自持启动），超时不直接取消子 Agent，而是激活预注册的汇报提取模块进行工具没收 + 注入超时提示，进入宽限期等待子 Agent 自主提交汇报。宽限期到期仍未汇报才构造超时汇报（Failure + 超时信息）并经句柄 `SetReport` 递交——**子 agent 视角超时终止语义 = 直接递交汇报（不 ct 硬取消，句柄销毁自然收敛流程）**。超时触发前若 HasReport=true（子 Agent 已提交汇报），不触发没收。读档后没收状态重置（不持久化）。**仅[父侧兜底超时](#父侧兜底超时parent-fallback-timeout)用 ct 取消**。参考 swebench 项目 ToolGate 机制，泛化到 ams 核心。

**父侧兜底超时（Parent Fallback Timeout）**：
父 agent 侧（`SubAgentDelegationService`）持有的更宽松兜底超时，兜「子 agent 流程启动异常、`AgentFlowModule` 委托超时计时未启动」的极端情况。值 = 推导值 `BackendTimeout + 宽限期(5min) + buffer(2min)`；触发行为 = `Cancel LinkedCts` + 汇报 Failure（ct 硬取消）。是**唯一用 ct 取消的超时路径**，与[超时保护](#超时保护timeout-protection)的子 agent 视角「直接递交汇报」严格区分。

**汇报提取模块（Report Extraction Module）**：
超时保护的核心模块，子 Agent 创建时预注册（休眠态），超时触发时激活。实现三接口：(1) IToolVisibilityContributor（黑名单模式）--激活后 GetExcludedTools() 返回 ToolRegistry.GetAll() 全部工具名 - {SubmitReport}，没收所有工具迫使子 Agent 只能调 SubmitReport；(2) IContextContributor--激活后 Build() 注入超时提示（已超时，立即汇报）；(3) IRequestCancellationTokenContributor--休眠态也暴露可取消 CT（被 RunFlowSystem 链入），激活时 Cancel 当前请求 CTS 打破 in-flight LLM 请求 pending 死锁，新建 CTS 供后续迭代。休眠态不影响子 Agent 正常运行（不没收、不注入提示）。

**工具没收（Tool Confiscation）**：
超时保护的核心动作。汇报提取模块激活后，通过 GetExcludedTools() 黑名单排除子 Agent 所有注册工具（仅保留 SubmitReport 可见）。黑名单来源为 ToolRegistry.GetAll() 全部注册工具名 - {SubmitReport}，确保除 SubmitReport 外所有工具（含 inquiry/KB/文件窗口等非 Role 白名单工具）均被没收。GetExcludedTools 是全局差集，只会排除可见工具中匹配的名称。

**宽限期（Grace Period）**：
超时保护中工具没收后到强制构造超时汇报之间的等待窗口（5 分钟）。宽限期内：子 Agent 仅可见 SubmitReport；[ParseStep](../Systems/CONTEXT.md) 空回复 nag 保留（推动子 Agent 提交汇报）但写 Failure 汇报被抑制（`ReportExtractionModule.IsInGracePeriod` 标志，达 3/5 阈值仅 nag）；宽限期 Timer 自持于 [汇报提取模块](#汇报提取模块report-extraction-module)（到期兜底递交）。子 Agent 在宽限期内调 SubmitReport = 正常完成；宽限期到期 = 构造超时汇报（Failure）+ 经句柄 `SetReport` 递交（不 ct 取消，句柄销毁自然收敛）。

**Grill 委托后端（GrillBackend）**：
委托后端的一种实现，与 `SubAgentBackend`、`InternalDelegationBackend` 并列，TypeId="GrillBackend"。grill 模式下子 agent 对齐阶段的 Q&A 编排者，不走传统 `ExecuteAsync` 流程。后端三件套：
- **GrillBackendDefinition**（`BackendDefinition` 子类，TypeId="GrillBackend"）：工厂方法创建 `GrillBackendModule`，注册到 `BackendDefinitionRegistry`。
- **GrillBackendModule**（`DelegationBackendModule` 子类）：持 `TempParentAgent`（临时父，不归档）+ `CurrentAnswerSignal`（配对信号，不归档）。`CreateSystems` 创建 `GrillBackendSystem`。`OnDestroy` 销毁临时父 + 取消信号。
- **GrillBackendSystem**（`SystemBase, IDelegationBackendSystem`）：`EnsureTempParent` 创建临时父（GrillAnswererRole + GrillAnswererModule + DocManagerModule.CreateForTempParent）；`DestroyTempParent` 销毁临时父。ExecuteAsync 占位（AskQuestion 工具直接编排）。
GrillBackend 由子 agent 的 AskQuestion 工具经 `agent.RegisterBackendModule` 直接创建，不走 `DelegationHandlerModule.CreateBackend` 工厂路径。

**临时父 Agent（Temp Parent Agent）**：
Grill 模式对齐阶段的父 Agent 克隆，持 `GrillAnswererRole` + `GrillAnswererModule` + `DocManagerModule`（`CreateForTempParent`，管理需求/实现文档文件系统存储，2026-07-27 重构替代 KBConnectorModule/TaskKBStore）。V2 裁定 a：单临时父跨多轮，AskQuestion 复用同一切换。SwitchToImplementation 或子退出后销毁。不归档（GrillBackendModule.WriteArchive 为空，读档后下次 AskQuestion 重建）。

**AskQuestion/AnswerComplete 阻塞信号模式**：
grill 对齐阶段的 Q&A 协议（取代旧询问-解答协议用于 grill 模式）。子 agent AskQuestion 创建配对信号 TCS → 注入临时父 GrillAnswererModule.AnswerSignal → 投递提问到临时父 → await 信号。临时父回答完成后调 AnswerComplete → signal.TrySetResult(true) → 子解除阻塞。临时父不阻塞（持续运行，等待下一轮提问）。

**agent-委托归档链**：
存档责任链从"agent-agent"改为"agent-委托后端-子资源"。`ArchiveSystem` 遍历 agent 容器的 `DelegationBackendModule` 触发 `backend.System.Archive()`，后端 System 负责其子资源归档（递归）。读档：存档方向引用→叶子（父引用子存档 ID），执行顺序叶子→根（子先存档）。读档重建时 `ArchiveSystem` 遍历后端模块触发 `backend.System.RestoreAsync`，后端重建句柄+TCS+恢复执行。

~~**委托协议模块（DelegationProtocolModule）**~~（已删除，ADR 0030）：合并到 `InstructionModule` 条件贡献。

~~**内部委托模块（InternalDelegationModule）**~~（已删除）：
~~普通模块，内部委托（MRA）数据容器。持内部委托运行时数据，7 字段。`IContextContributor`（→ `"goal"` section）+ `IToolVisibilityContributor`（贡献 `SubmitInternalReport`）。~~ MRA 已迁移到委托后端框架（`InternalDelegationBackendModule` + `InternalDelegationContextModule`）。

~~**内部汇报模块（InternalReportModule）**~~（已删除）：
~~普通模块，内部委托汇报数据容器。~~ 已迁移到 `DelegationBackendModule` 基类（汇报数据 + `Build()` 贡献 delegation section）。

**内部委托后端（InternalDelegationBackend）**：
委托后端的一种实现，与 `SubAgentBackend` 并列。同一 Agent 内切换 Role 执行委托，不创建子 Agent。后端三件套：`InternalDelegationBackendDefinition`（`BackendDefinition` 子类，TypeId="InternalDelegationBackend"）+ `InternalDelegationBackendModule`（持 `TargetRoleId`/`OriginRoleId`/`ReportTcs`/`IsActive`）+ `InternalDelegationBackendSystem`（`IDelegationBackendSystem` 实现，`ExecuteAsync` 记录原 RoleId -> 切目标 Role -> await ReportTcs -> 切回原 Role -> `handle.SetReport`）。内部委托类型是 `DelegationDefinition` sealed 子类，`BackendDefinitionId="InternalDelegationBackend"`，`BackendConfig` 为 `InternalDelegationBackendConfig`（持 `TargetRoleId`）。agent 不直接发起内部委托（不在 `AllowedDelegationTypes` 白名单），由触发 tool 经 `DelegationHandlerModule.CreateBackend` 发起。Role 切换经 `RoleSwitchSignal` 接入 `RoleSwitchSystem`。

**内部委托上下文模块（InternalDelegationContextModule）**：
被委托侧普通模块，与 `DelegationModule` 对称（DelegationModule 用于子 Agent 场景，本模块用于同 Agent 内 Role 切换场景）。持格式化委托内容 + 后端模块引用（运行时对象）。`IContextContributor`（-> `"goal"` section，委托内容 + 汇报要求）+ `IToolVisibilityContributor`（贡献 `SubmitReport`）。由 `InternalDelegationBackendSystem.ExecuteAsync` 创建并注册到 Agent，完成后移除。

**通用 Role 可见性机制（Role Visibility）**：
同一 Agent 内 Role 切换后，不同 Role 期间产生的对话记录按 Role 区分可见性。两层：(1) 生成者标记 `OwnerRoleId`--`AssistantRecord`/`ToolCallRecord`/`ToolResultRecord` 产生时取当前 `Owner.Role.RoleId` 填入，用户输入取特殊值 `"UserInput"`；(2) 通用投影规则--经 `RecordPostProcessModule` 按 `currentRole` 路由 handler，**默认 handler 仅屏蔽 `ContextManagerRole` 的 record**（`OwnerRoleId=="ContextManagerRole"` 且当前 role 非 ContextManagerRole 时删除，其余全部保留，含其他 Role 的 record 与 UserInput 常驻）。可见性是通用 Role 机制，不和委托本身耦合。内部委托 Role 切换只是触发该机制的场景之一。上下文注入条目（委托/汇报、skill）也经此后处理按同一规则过滤，获得与对话历史一致的可见性。
_Avoid_: Role 过滤器、Role 遮罩、删除非当前 Role 的 record（旧文档描述，实际默认仅屏蔽 ContextManagerRole）

**Role 切换机制（RoleSwitchSystem）**：
附着于 `RoleModule` 的 System，编排 Role 切换。由 `RunFlowSystem` 的 `RoleSwitchSignal` 分支调用，异常由 `RunFlowSystem` 处理。`RoleModule` 作为"Role 管理器"，实例稳定，切换时更换内部数据。

**临时 Agent（Temporary Agent）**：
普通 Agent + 设计保证不归档。`AgentRegistry` 正常注册，`Destroy` 正常工作。崩溃即丢失（无存档恢复）。服务于询问-解答协议等短命场景。**grill 模式中临时父（Temp Parent Agent）是临时 Agent 的典型用例**，由 `GrillBackendSystem.EnsureTempParent` 创建，ArkQuestion 复用。

## 委托工具集

**委托工具集（DelegationTools）**：
内置静态工具类（`src/Tools/BuiltIn/DelegationTools.cs`），5 个 `[ToolFunction]` 方法，经 `ToolReflectionScanner.ScanType` 注册：
- `SubmitDelegation`：经 `DelegationHandlerModule.SubmitDelegation` 产生委托后端服务+获取句柄，登记活跃 agent 句柄，**同步返回"已发起"确认**（`{started, delegationId}`，不 `await handle.ReportTask`、不重写汇报）；汇报经 `DelegationHandlerModule.Build` 异步注入下一轮上下文（[异步汇报](Systems/CONTEXT.md)，R7 委托异步化）。委托 JSON 中不包含 Role 选择。
- `SubmitReport`：新增 `reportTypeId` 参数。经 `DelegationModule.ParentDelegationHandler.FindByChildAgentId` 查父侧 `DelegationBackendModule` 写入汇报+取消 LinkedCts。
- `ListDelegations`：按 `AllowedDelegationTypes` 过滤，直接返回 JSON（不变）。
- `GetDelegationSchema`：返回委托 Schema（不再注入汇报 Schema/`reportTypes[]`——汇报类型由 `DelegationModule` goal 区注入，汇报 Schema 经 `GetReportSchema` 按需查询）。
- `LoadAgentArchive`：经 `DelegationHandlerModule.FindByChildArchiveId` 找后端模块 → 调后端 `ReactivateAsync` + `await newHandle.ReportTask`。

工具经 `ToolCallContext` 注入（G1）访问 `context.Agent`。**委托工具走 Role 的 `AllowedToolNames` 白名单**：AdapterRole 白名单含三个发起侧工具 + `LoadAgentArchive`，专业 Role 白名单含 `SubmitReport`。

## 询问-解答协议

被委托子 Agent 遇歧义向父方询问、父方经临时 Agent（AnswererRole）代答的交互协议，与委托-汇报对称。父 Agent 全程阻塞不感知询问（委托期间阻塞在 SubmitDelegation）。ADR 0031。**grill 模式已迁移到新的 AskQuestion/AnswerComplete 阻塞信号模式**（ADR 0035），<strong>询问-解答协议源码已删除。</strong>

**AnswererRole**：普通内置 Role（非 grill 专属），5 只读 Basic + ReplyInquiry，不可委托/汇报/写文件。临时 Agent 专用，服务于询问-解答协议。**grill 模式现已独立使用 GrillAnswererRole**（AnswerComplete + WriteContextEntry + WriteImplementationDoc + InheritContext + 只读 Basic），不再是 AnswererRole 的扩展变体。

**AnswerModule**（子 Agent 侧，goal section，优先度 125）：询问-解答记录权威容器。InquiryAnswerEntry 列表 + AnswerState(Empty/Inquiring/Answered/Closed) 派生门面。IToolVisibilityContributor(Answered→CloseInquiry)。归档序列化。SubmitInquiry 首次调用时注册。

**InquiryModule**（临时 Agent 侧，inquiry section，优先度 125）：承载询问内容展示给 AnswererRole。InquiryEntry 列表 + DelegationId/ChildArchiveId。归档序列化（深拷贝用）。

**InquiryProjectionModule**（临时 Agent 侧，后处理层，优先度 300）：InsertBeforeByTagOperation 对父 DelegationModule 委托内容包装"仅供理解背景，不是你的任务"，防任务冲突。无持久化状态。

**SubmitInquiry**（子 Agent 侧工具）：阻塞 await AnswerSource，收到解答后返回解答 JSON。RestoreStrategy=Normal，读档恢复幂等。可见性由 DelegationModule active 贡献。工具描述引用 InquirySchemaRegistry.InquirySchema 指导填写。

**ReplyInquiry**（临时 Agent 侧闭包工具）：运行时从 AnswerModule.GetCurrentInquiryId 取当前询问。可见性由 AnswererRole 白名单贡献。

**InquirySchemaRegistry**：全局询问-解答 Schema 注册表（静态类）。

**CloseInquiry**（子 Agent 侧工具）：Answered→Closed，可重入。可见性由 AnswerModule Answered 状态贡献。

**ArchiveReason.InquirySubmitted**：询问中间态归档标记（SubmitInquiry 后归档子 Agent，AnswerModule entries 存活）。不驱动恢复分流。

**临时 Agent**：委托结束统一销毁，跨轮次复用（保留对话历史）。不归档（崩溃即丢失，重建时重新拷贝父上下文）。R4 拷贝范围：10 核心模块（Role=AnswererRole 替换）+ 父 ConversationModule entries + 父普通模块深拷贝（IArchiveSerializable 序列化/反序列化，排除 DelegationBackendModule/AnswerModule + 核心框架）。

## 内部委托后端体系

**内部委托后端（InternalDelegationBackend）**：
同一 agent 内切换 role 执行委托的后端，不创建子 Agent。与 `SubAgentBackend` 并列，同为 `BackendDefinition` 子类。`BackendDefinitionRegistry` 静态构造函数自动注册 `InternalDelegationBackendDefinition.Instance`。委托定义通过 `BackendDefinitionId = "InternalDelegationBackend"` + `BackendConfig = new InternalDelegationBackendConfig(targetRoleId)` 指定使用此后端。

**InternalDelegationBackendConfig**：
内部委托后端的配置（`BackendConfig` 子类），持 `TargetRoleId: string`（内部委托的目标 RoleId）。

**InternalDelegationBackendDefinition**：
内部委托后端的框架级定义（`BackendDefinition` 子类），TypeId=`"InternalDelegationBackend"`。`CreateBackendModule` 工厂从 `BackendConfig` 提取 `InternalDelegationBackendConfig.TargetRoleId` 创建 `InternalDelegationBackendModule`。

**InternalDelegationBackendModule**：
内部委托后端模块（`DelegationBackendModule` 子类）。特有字段：`TargetRoleId`（目标 RoleId）+ `OriginRoleId`（原 RoleId）+ `ReportTcs: TaskCompletionSource<Report>`（汇报完成信号）+ `IsActive: bool`（执行中标记）。`CreateSystems` 创建 `InternalDelegationBackendSystem`。`WriteArchive`/`ReadArchive` 追加持久化 `OriginRoleId`/`TargetRoleId`/`IsActive`（`ReportTcs` 为运行时对象不存档，读档重建）。`OnDestroy` 若 `ReportTcs` 未完成则 `TrySetResult(Failure)`（防止 `ExecuteAsync` 永久挂起）。子类不覆写 `Build()`（基类 `DelegationBackendModule.Build` 在 `HasReport` 时注入 delegation section，`ChildArchiveId` 为空自然跳过子 Agent 存档提示）。子类不覆写 `GetVisibleTools()`（基类返回 `LoadAgentArchive` 仅在 `HasReport && ChildArchiveId 非空` 时，内部委托 `ChildArchiveId` 恒空故返回空集）。

**InternalDelegationBackendSystem**：
内部委托后端专属 System（`SystemBase, IDelegationBackendSystem`）。执行流程：
- `ExecuteAsync(handle)`：记录 `OriginRoleId` → 格式化委托 → 创建 `InternalDelegationContextModule` 并注册 → `IsActive=true` → `await ReportTcs.Task`（等待 `SubmitReport` 触发）→ `IsActive=false` → 移除 `contextModule` → `handle.SetReport(report)`。
- 不投递 `RoleSwitchSignal`（切目标由触发 tool 投递，切回由 `SubmitReport` 投递）。
- `Abort()`：`ReportTcs.TrySetResult(Failure)`。
- `Archive()`：空操作（`Module.WriteArchive` 已覆盖）。
- `ReactivateAsync`：抛 `NotSupportedException`（内部委托无 `ChildArchiveId`）。
- `RestoreAsync(handle)`：重建 `contextModule.BackendModule` 引用（运行时对象不存档）→ `IsActive=true` 时切回原 role + 移除 contextModule + `SetReport(Failure)`；`IsActive=false` 时 `SetReport` 已存汇报。

**InternalDelegationContextModule**：
被委托侧数据容器（普通模块，`IContextContributor`[120] + `IToolVisibilityContributor`）。持 `FormattedDelegation`（格式化委托内容）+ `BackendModule`（后端模块引用，运行时对象不存档）+ `DelegationTypeId`。`Build()` 贡献 `"goal"` section（委托内容 + 汇报类型列表 + `SubmitReport` 提示）。`GetVisibleTools()` 返回 `{"SubmitReport"}`。`BackendModule` 引用读档时经 `_storedDelegationId` + `SetBackendModule()` 重建。

**通用 role 可见性机制**：
基础设施，内部委托 role 切换依赖：
- **OwnerRoleId 标记**：`ReplyParseSystem` 在创建 `AssistantRecord`/`ToolCallRecord` 时传递当前 `RoleId` 作为 `OwnerRoleId`；`ToolExecutionSystem` 在写 `ToolResultRecord` 时从 `CallRecord` 继承 `OwnerRoleId`；`UserRecord` 默认 `OwnerRoleId="UserInput"`。确保每次对话轮次的 record 都带归属标记。
- **全局删除 handler**：`RecordPostProcessModule` 支持 `RegisterGlobal`/`UnregisterGlobal` 注册全局 `PostProcessHandler`（对所有 record 生效，区别于按 `ownerRole` 分组的 `_handlers`）。`Build()` 处理 record 时先跑全局 handler：返回空列表=删除该 record（添加 `RemoveOperation`），返回非空=放行继续 ownerRole handler。Agent 构造时（`!isLoading`）自动注册全局删除 handler：`OwnerRoleId` 非空且不等于当前 `RoleId` 且不为 `"UserInput"` → 删除；否则保留。`UserInput` 常驻可见（对所有 role 可见）。
- **功能后端按需包裹**：压缩等具体业务内部委托迁移后可在其专属 handler 中按需包裹 record（如压缩投影），不经此通用机制。

**MRA 死代码已删除**：
旧 MRA（Multi-Role Agent）代码已全部删除（原 `#if false` 包裹）：
- ~~`src/Definitions/InternalDelegationDefinition.cs`~~（已删除）
- ~~`src/Definitions/InternalDelegationTypeRegistry.cs`~~（已删除）
- ~~`src/Modules/InternalDelegationModule.cs`~~（已删除）
- ~~`src/Modules/InternalDelegationHandlerModule.cs`~~（已删除）
- ~~`src/Modules/InternalReportModule.cs`~~（已删除）
- ~~`src/Systems/InternalDelegationHandlerSystem.cs`~~（已删除）
- ~~`src/Systems/DelegationHandlerSystem.cs`~~（已删除）
- ~~`src/Definitions/BuiltIn/BuiltInInternalDelegations.cs`~~（已删除）
- ~~`src/Definitions/BuiltIn/CompressionRole.cs.dead`~~（已删除）
- ~~`src/Definitions/BuiltIn/ContextCompressionDelegation.cs.dead`~~（已删除）
- ~~`tests/Orange.Ams.Tests/InternalDelegationModuleTests.cs`~~（已删除）
- ~~`tests/Orange.Ams.Tests/InternalReportModuleTests.cs`~~（已删除）
- ~~`src/Tools/BuiltIn/InquiryTools.cs`~~（已删除）
- ~~`src/Tools/BuiltIn/InternalDelegationTools.cs`~~（已删除）
- ~~`tests/Orange.Ams.Tests/GrillDelegationModuleTests.cs`~~（已删除）
- ~~`tests/Orange.Ams.Tests/ReportModuleInquirySignalTests.cs`~~（已删除）
- ~~`tests/Orange.Ams.CompressionIntegrationTests/CompressionIntegrationTests.cs`~~（已删除）

所有 MRA 功能已迁移到委托后端框架（`InternalDelegationBackend*` + `InternalDelegationContextModule` + 通用 role 可见性机制）。

## 项目规划者与多阶段后端

**多阶段委托后端（Phased Delegation Backend）**：
委托后端的一种实现，与 `SubAgentBackend`、`InternalDelegationBackend`、`GrillBackend` 并列。同一 Agent 内通过工具触发 Role+工具集切换，按 [阶段转换声明](#阶段转换声明phase-transition-declaration) 推进多个任务阶段。每个阶段对应独立 `RoleDefinition`（不同提示词 + 不同工具白名单），阶段转换由 Agent 调用专用转换工具触发，经 `RoleSwitchSystem` 切换 Role。阶段转换方向由转换声明控制，可线性推进也可循环回退。阶段管理逻辑由 [阶段管理模块](#阶段管理模块phasemanagementmodule) 承载（从后端模块提取），后端模块仅保留委托执行职责（child agent 生命周期）。所有阶段的对话记录共享可见性--由阶段管理模块注册允许跨阶段 RoleId 的自定义 handler。首个项目规划者使用此后端，三阶段线性：规划 -> 执行 -> 验证。循环项目规划者（LPP）不使用委托后端，直接由根 Agent 绑定阶段管理模块，六阶段（Phase 0 日常维护 + 五阶段开发循环）：信息收集和代码基线构建 -> grill需求对齐和本轮循环计划 -> 执行计划 -> 验收review -> 善后 -> 信息收集和代码基线构建（循环）。
_Avoid_: 将多阶段后端与 `InternalDelegationBackend` 混淆（后者是 2-Role 切换并返回原 Role，前者是 N-阶段按转换声明推进，可循环）；将阶段管理模块与委托后端模块混淆（阶段管理模块管阶段状态+转换+可见性，委托后端模块管 child agent 生命周期）

**任务阶段（Task Phase）**：
多阶段委托后端中 Agent 的生命周期分段。每个阶段有独立的 `RoleDefinition`（提示词 + 工具白名单），阶段内 Agent 围绕该阶段职责工作。阶段间按 [阶段转换声明](#阶段转换声明phase-transition-declaration) 推进，可线性也可循环。项目规划者的三个阶段：Phase 1 规划（信息收集+初始计划）、Phase 2 执行（委托分发+动态计划+软验收+重试）、Phase 3 验证（集成测试+修复+汇报）。循环项目规划者的五个阶段：Phase 1 信息收集和代码基线构建、Phase 2 grill需求对齐和本轮循环计划、Phase 3 执行计划、Phase 4 验收review、Phase 5 善后。

**阶段转换声明（Phase Transition Declaration）**：
[阶段管理模块](#阶段管理模块phasemanagementmodule) 中每个阶段声明的转换规则。仅显式声明**出转换**（当前阶段可切换到哪些目标阶段，用 phase index 数组表示），**入转换**从出转换反向推导（不显式存储）。转换工具调用时模块校验当前阶段的出转换是否包含目标阶段，非法转换拒绝。线性推进是转换声明的特例（每阶段仅声明到下一阶段的出转换）。循环回退通过声明回退方向的出转换实现（如 Phase 5 -> Phase 1）。配置由 [阶段管理配置](#阶段管理配置phasemanagementconfig) 统一承载，委托后端场景经 `PhasedPlanningBackendConfig` 包装传递，LPP 根 Agent 直接构造。替换原"线性推进不可逆"语义。
_Avoid_: 将转换声明与工具可见性混淆（转换声明控制后端是否接受转换，工具可见性控制 LLM 能否看到转换工具）

**阶段转换（Phase Transition）**：
Agent 通过调用专用转换工具触发 [阶段管理模块](#阶段管理模块phasemanagementmodule) 切换到目标阶段 Role。转换工具由阶段管理模块贡献可见性（当前阶段有出转换时可见），转换合法性由 [阶段转换声明](#阶段转换声明phase-transition-declaration) 控制。校验通过后经 `RoleSwitchSystem` 切换到目标阶段 Role，新 Role 的工具白名单自动生效。

**阶段转换工具（Phase Transition Tool）**：
触发阶段转换的专用工具。由 [阶段管理模块](#阶段管理模块phasemanagementmodule) 经 `IToolVisibilityContributor` 贡献可见性（当前阶段有出转换时可见，终态阶段自动隐藏），不在阶段 Role 的 `AllowedToolNames` 白名单中。`AdvancePhase` 无参数，自动推进到当前阶段的唯一出转换目标（0 个目标返回错误"已是最后阶段"，2+ 个目标返回错误并列出可用目标）。工具经 `context.Agent.GetModule<PhaseManagementModule>()` 直接查找模块。模块校验 [阶段转换声明](#阶段转换声明phase-transition-declaration) 的出转换是否包含目标阶段，校验通过后经 `RoleSwitchSystem` 切换到目标阶段 Role，新 Role 的工具白名单自动生效。未来多目标场景可新增 `GoToPhase(int targetPhaseIndex)`。

**阶段管理模块（PhaseManagementModule）**：
普通模块（`ModuleBase`），非框架模块，条件注册。注册在运行阶段的 Agent 上（多阶段委托后端的 child agent，或 LPP 根 Agent）。从 `PhasedPlanningBackendModule` 提取，统一承载阶段管理职责：持 `CurrentPhaseIndex`（当前阶段索引）+ `PhaseRoleIds`（各阶段 RoleId 数组）+ [阶段转换声明](#阶段转换声明phase-transition-declaration)（出转换规则）+ `LoopCount`/`MaxLoopCount`（循环计数器，仅循环场景）+ `ExitPhaseIndex`（退出态阶段索引，仅 LPP 场景）。实现 `IContextContributor`（注入当前阶段信息+可用转换）+ `IToolVisibilityContributor`（贡献阶段转换工具，当前阶段有出转换时可见）。提供 `TryTransitionTo(targetPhaseIndex)` 方法：校验出转换 -> 检查循环计数器 -> 经 `RoleModule.SwitchRole` 切换 Role。提供 `NotifyUserInput()` 方法：退出态收到新用户消息时自动重置 `LoopCount`（由 `AgentFlowModule.SubmitUserInput` 调用，LLM 不感知）。注册共享阶段可见性 handler。归档/读档自行持久化阶段状态。委托后端场景由 `PhasedPlanningBackendSystem` 创建并注册到 child agent；LPP 场景由宿主创建并注册到根 Agent。
_Avoid_: 将阶段管理模块与委托后端模块混淆（阶段管理模块管阶段状态+转换+可见性，委托后端模块管 child agent 生命周期+汇报）；将阶段管理模块与 RoleModule 混淆（RoleModule 管 Role 数据，阶段管理模块管阶段间转换编排）

**阶段管理配置（PhaseManagementConfig）**：
[阶段管理模块](#阶段管理模块phasemanagementmodule) 的配置数据，被委托后端和 LPP 共享。持 `PhaseRoleIds: string[]`（各阶段 RoleId）+ `MaxLoopCount: int?`（循环上限，null = 无上限/线性场景）+ `ExitPhaseIndex: int?`（退出态阶段索引，null = 无退出概念/线性场景；LPP 配置为 0，即 Phase 0 日常维护态，用于热重启 LoopCount 自动重置）+ `IsolatedPhaseIndices: int[]?`（隔离阶段索引列表，隔离阶段看不到其他阶段但其他阶段可能看到它；LPP 配置为 [0]，Phase 0 双向隔离）+ `HiddenPhaseIndices: int[]?`（隐藏阶段索引列表，其他阶段看不到隐藏阶段但隐藏阶段自身可看到所有非隔离阶段；LPP 配置为 [0,5]，Phase 0 双向隔离 + Phase 5 善后隐藏）+ `DailyPhaseIndex: int?`（日常维护阶段索引，`ReturnToDaily` 工具的目标阶段；LPP 配置为 0）。委托后端场景经 `PhasedPlanningBackendConfig.PhaseManagement` 包装传递；LPP 根 Agent 场景由宿主直接构造。

**共享阶段可见性（Shared Phase Visibility）**：
多阶段 Agent 中，非隔离/非隐藏阶段的对话记录互相可见。与通用 Role 可见性机制（切换 Role 后删除非当前 Role 的记录）相反。实现方式：[阶段管理模块](#阶段管理模块phasemanagementmodule) 在注册时为每个阶段 RoleId 注册自定义 handler（按 currentRole 路由查找，替代默认隔离 handler）。[阶段管理配置](#阶段管理配置phasemanagementconfig) 的 `IsolatedPhaseIndices` 指定隔离阶段（注册限制性 handler，仅看到自己 + UserInput）。`HiddenPhaseIndices` 指定隐藏阶段（其他阶段的 allowed 集合排除隐藏阶段 RoleId）。同时处于隔离和隐藏的阶段（如 LPP Phase 0）实现双向隔离：看不到其他阶段，也不被其他阶段看到。隐藏阶段自身的 allowed 集合（`fullAllowedOwnerIds`）排除隔离阶段 RoleId，确保隐藏阶段也看不到隔离阶段。LPP 配置：`IsolatedPhaseIndices=[0]`（Phase 0 双向隔离），`HiddenPhaseIndices=[0,5]`（Phase 0 双向隔离 + Phase 5 善后隐藏），Phase 3 不再隔离。

**计划文档（Plan Document）**：
项目规划者用文件工具（`WriteFile`/`ReplaceInFile`）在工作区维护的 `.md` 文件，记录任务列表、依赖关系和完成状态。Phase 1 创建初始粗略计划，Phase 2 每完成一个委托后重审并更新。文档格式和修改逻辑由提示词设计，不引入专门模块。
_Avoid_: 将计划文档与 [DocManagerModule](#docmanagermodule) 管理的需求/实现文档或 `CONTEXT.md` 混淆--计划文档是工作区文件，由规划者 LLM 自主维护

**动态计划（Dynamic Planning）**：
项目规划者的规划方式。先创建粗略计划，每完成一个委托后重审计划，可更新/插入/调整任务顺序或依赖。计划随执行演进，非一次性固定。与固定计划相对。

**软验收 / 硬验收**：
项目规划者的两层验收机制。软验收在 Phase 2 执行，规划者自行审阅（文件抽查 + 汇报审阅），大规模验证可要求代码实现者在委托中运行测试并汇报结果。硬验收在 Phase 3 执行，规划者用 `ExecuteShell` 运行全量测试和构建，以客观结果判定。

**读档重试 / 新委托重试（Archive Reload Retry / Fresh Delegation Retry）**：
Phase 2 软验收失败后的两级降级重试机制。读档重试：`LoadAgentArchive` 唤醒已归档子 Agent，注入失败原因重试（保留上下文记忆）。新委托重试：`SubmitDelegation` 全新子 Agent，委托 JSON 包含失败上下文（无记忆但全新视角）。各 1 次后仍失败则修改计划。

**ProjectPlanningDelegation**：
项目规划委托类型，交付型委托。委托表单 `ProjectPlanningForm`：主需求描述（`Task`）+ 需求细则列表（`Requirements`）+ 可选现有上下文（`ExistingContext`）。使用多阶段委托后端。专属汇报 `ProjectCompletionReport` + 通用汇报。降级为目录/类库级规划者后，由 LPP 在 Phase 3 委托，负责目录或类库级开发统筹，保留三阶段线性流程。由 `AdapterRole` 在估计代码量 >= 500 行且不启用 LPP 时发起，或由 LPP 发起。

**ProjectCompletionReport**：
项目规划者的专属汇报类型。字段：完成状态（`Status`: success/partial/failure）+ 项目概述（`Summary`）+ 文件列表（`Files`）+ 运行方式（`HowToRun`，可选）+ 遗留问题（`RemainingIssues`，可选）。Phase 3 结束后由规划者经 `SubmitReport` 提交。

**PlannerPlanningRole / PlannerExecutionRole / PlannerVerificationRole**：
项目规划者的三个阶段 Role，均为 `RoleDefinition` sealed 子类。`PlannerPlanningRole`：Phase 1 规划，读工具+写工具（计划文档）+`AdvancePhase`，无 ExecuteShell/SubmitDelegation。`PlannerExecutionRole`：Phase 2 执行，读工具+写工具+委托工具+`LoadAgentArchive`+`AdvancePhase`，无 ExecuteShell。`PlannerVerificationRole`：Phase 3 验证，读工具+写工具+`ExecuteShell`+`SubmitReport`，无委托工具。三个 Role 共享阶段可见性。项目规划者降级为目录/类库级规划者后，三阶段流程不变，由 LPP 在 Phase 3 委托。

## 循环项目规划者（LPP）

**循环项目规划者（Loop Project Planner，LPP）**：
重量级根 Agent 工作模式，六阶段（Phase 0 日常维护 + 五阶段开发循环）。LPP 直接替代 [AdapterRole](../../docs/context/role-instances/CONTEXT.md) 作为根 Agent（主 Agent），接收用户输入，不经过委托生成。Phase 0 日常维护：轻量级直接与用户交涉，处理简单 bug 修复和问题回答，判断任务复杂度决定是否进入开发循环。五阶段开发循环：Phase 1 信息收集和代码基线构建 -> Phase 2 grill需求对齐和本轮循环计划 -> Phase 3 执行计划 -> Phase 4 验收review -> Phase 5 善后 -> Phase 1（循环）。LPP 无 DelegationModule、无 SubmitReport（根 Agent 语义）。六阶段各对应独立 `RoleDefinition` sealed 子类：`LppDailyRole`（Phase 0 日常维护）/ `LppInfoRole`（Phase 1）/ `LppPlanningRole`（Phase 2）/ `LppExecutionRole`（Phase 3）/ `LppReviewRole`（Phase 4）/ `LppAftermathRole`（Phase 5）。直接创建 LPP 根 Agent（与 AdapterRole 创建方式一致），绑定 [阶段管理模块](#阶段管理模块phasemanagementmodule)。Phase 0 -> Phase 1 经 `EnterDevelopmentCycle` 工具触发；Phase 1-5 间经 `AdvancePhase` 工具触发；Phase 4 -> Phase 0 经 `ReturnToDaily` 工具触发。转换合法性由模块校验。配置：`PhaseRoleIds` 6 元素，`MaxLoopCount=5`，`ExitPhaseIndex=0`（Phase 0 日常态），`IsolatedPhaseIndices=[0]`（Phase 0 双向隔离），`HiddenPhaseIndices=[0,5]`（Phase 0 双向隔离 + Phase 5 善后隐藏），`DailyPhaseIndex=0`。
_Avoid_: 将 LPP 与委托类型混淆（LPP 是根 Agent 工作模式，不是委托类型）；将 LPP 与 ProjectPlanningDelegation 混淆（后者是目录级三阶段线性委托，前者是项目级六阶段根 Agent）

**LPP 循环退出机制**：
Phase 4 验收完成后，LLM 向用户汇报结果并提供 `ReturnToDaily`（验收通过，回归日常维护）和 `AdvancePhase`（验收不通过，进入 Phase 5 修正）两个工具的效果提示，由用户决定调用哪个。用户调 `ReturnToDaily` -> 回归 Phase 0 日常维护 -> `FlowIdle`（等待用户输入）。用户调 `AdvancePhase` -> Phase 5 善后 -> `AdvancePhase` -> Phase 1（下一轮，LoopCount 递增）。达 `MaxLoopCount` 时 Phase 4 的 `AdvancePhase` 隐藏，LLM 只能推荐 `ReturnToDaily`。`ReturnToDaily` 重置 LoopCount=0。

**阶段边界提示（Phase Boundary Notice）**：
[阶段转换工具](#阶段转换工具phase-transition-tool)（`EnterDevelopmentCycle`/`ReturnToDaily`）成功切换时向对话历史注入的一条记录，标记开发循环期间的输入范围。入口边界提示（`EnterDevelopmentCycle` 注入）与出口边界提示（`ReturnToDaily` 注入）之间的用户输入构成一次开发循环的输入区间。每次进入/退出带递增序号（"第 N 次进入/退出开发循环"），序号持久化，进入与退出配对。归属 RoleId = `LppDailyRole`，仅 Phase 0（日常维护）可见，其他阶段不可见。Phase 0 回归后据此区分"开发循环期间的用户输入（面向 Phase 1-5 角色）"与"面向自己的日常维护请求"，防止把开发循环期间的输入误当作对自己的指令。
_Avoid_: 将边界提示与阶段转换工具结果（ToolResult）混淆（前者是注入对话历史的独立记录，后者是工具调用返回值）；将边界提示与 phase section 混淆（前者持久化于对话历史随归档/读档，后者由阶段管理模块每轮动态构建）

**LPP 热重启**：
LPP 退出循环后 Agent 保持存活（`FlowIdle`），用户可发新消息"热重启"。[阶段管理配置](#阶段管理配置phasemanagementconfig) 的 `ExitPhaseIndex` 标记退出态阶段（LPP = 3，即 Phase 4）。[阶段管理模块](#阶段管理模块phasemanagementmodule) 的 `NotifyUserInput()` 在退出态收到新 `UserInput` 时自动重置 `LoopCount=0`。由 `AgentFlowModule.SubmitUserInput` 调用，LLM 不感知、不主动调用。非退出态（如 Phase 2 grill 期间）收到用户消息不重置。

**LPP 原生 grill**：
LPP 直接 grill 用户（根 Agent 对用户），不经子 Agent 委托，与 [GrillBackend](#grill-委托后端grillbackend) 完全独立。Phase 2（`LppPlanningRole`）进行 grill 需求对齐，LLM 在回复中直接向用户提出结构化 grill 问题 -> `FlowIdle` -> 等待用户回复。无专门工具，自然对话式。每轮 grill 确认的决策立即填充到计划中。跨循环渐进式 grill 通过 [共享阶段可见性](#共享阶段可见性shared-phase-visibility) 实现--后续轮次 Phase 2 可看到之前轮次的 grill Q&A，自然提出更深入问题。

**LPP Phase 3 委托路由**：
Phase 3（`LppExecutionRole`）按 [任务颗粒度级别](#任务颗粒度级别task-granularity-level) 分流委托：文件级/类级 -> [ProjectPlanningDelegation](#projectplanningdelegation)（目录/类库级规划者，三阶段线性），方法级 -> CodeImplementation。可委托 CodeSearch/CodeAnalysis 了解现有代码。委托失败时 LLM 自主决策重试（`LoadAgentArchive` 读档重试 1 次 -> 新委托重试 1 次 -> 修改计划）。Phase 3 参与共享可见性，可看到 Phase 1/2/4/5 的上下文（除隐藏阶段）。

**LPP Phase 4 验收 review**：
Phase 4（`LppReviewRole`）对比需求和实现结果。可委托 CodeAnalysis 做代码 review + `ExecuteShell` 运行测试/构建（[硬验收](#软验收--硬验收)）。验收完成后向用户汇报结果，由用户决定：`ReturnToDaily` 回归 Phase 0 日常维护 或 `AdvancePhase` 进入 Phase 5 修正。达 MaxLoopCount 时 `AdvancePhase` 隐藏，只能 `ReturnToDaily`。

**LPP Phase 5 善后**：
Phase 5（`LppAftermathRole`）执行善后：`RequestContextCompression` 压缩上下文 + `CloseFileWindow` 关闭无用文件窗口 + `UpdatePlan` 标注本轮失败原因和下轮改进方向。善后完成后调 `AdvancePhase` -> Phase 1（下一轮）。热重启时 Phase 5 仍执行善后，旧计划由 Phase 2 自然替换。

**LPP 六阶段 Role**：
五个 `RoleDefinition` sealed 子类（`src/Definitions/BuiltIn/LppRoles.cs`），各持独立 `PromptText` + `AllowedToolNames` + `AllowedDelegationTypes`。`LppInfoRole`：只读工具 + CodeAnalysis/CodeSearch 委托。`LppPlanningRole`：只读工具 + UpdatePlan。`LppExecutionRole`：只读工具 + 委托工具（SubmitDelegation/ListDelegation/GetDelegationSchema/LoadAgentArchive），AllowedDelegationTypes={ProjectPlanning, CodeImplementation, CodeAnalysis, CodeSearch}。`LppReviewRole`：只读工具 + ExecuteShell + CodeAnalysis/CodeSearch 委托。`LppAftermathRole`：RequestContextCompression + CloseFileWindow + UpdatePlan。`AdvancePhase` 不在 Role 白名单中，由 [阶段管理模块](#阶段管理模块phasemanagementmodule) 贡献可见性。后续增加根 Agent 切换功能（LPP <-> AdapterRole）。

**分级委托体系（Hierarchical Delegation）**：
委托的层级指挥结构。LPP 作为根 Agent（替代 AdapterRole），在 Phase 3 按任务颗粒度分流委托：文件级/类级任务委托 [ProjectPlanningDelegation](#projectplanningdelegation)（目录/类库级规划者，三阶段线性），方法级任务直接委托 CodeImplementation。委托链：LPP（根）-> ProjectPlanningDelegation -> CodeImplementation（4 级），或 LPP（根）-> CodeImplementation（3 级，方法级任务）。各级职责：LPP 管项目级循环编排，ProjectPlanningDelegation 管目录级三阶段统筹，CodeImplementation 管代码级实现。各级超时 2 小时（暂定）。

**代码搜索者（Code Searcher）**：
从原 `CodeResearchRole` 拆分出的新 Role，负责单纯的相关代码搜索和目录总结--粗读了解文件作用，不深入代码内容。与代码分析者分工。委托类型 `CodeSearchDelegation`（新建，绑定 CodeSearcherRole）。工具白名单为全部只读工具 + `SubmitReport`，无 Shell，不可再委托（`AllowedDelegationTypes` 为空）。适合 LPP Phase 1"信息收集和代码基线构建"和需要快速建立项目全局认知的场景。
_Avoid_: 将代码搜索者与代码分析者混淆（前者只做搜索和目录总结，后者做有主题的深度代码分析并可委托搜索者）

**代码分析者（Code Analyzer）**：
从原 `CodeResearchRole` 拆分出的 Role（原 `CodeResearchRole` 改名为 `CodeAnalyzerRole`），负责有主题或任务的代码分析，如错误追踪和 code review。委托类型 `CodeAnalysisDelegation`（原 `CodeResearchDelegation` 改名，绑定 `CodeAnalyzerRole`），继承现有 6 步研究流程 WorkflowPrompt。工具白名单为全部只读工具 + `SubmitReport` + 委托工具（`SubmitDelegation`/`ListDelegation`/`GetDelegationSchema`）。持 `AllowedDelegationTypes = {CodeSearch}`，可委托代码搜索者处理简单搜索任务，提升大型项目效率。适合 LPP Phase 4"验收review"和需要深度代码分析的场景。

## 任务颗粒度级别

**任务颗粒度级别（Task Granularity Level）**：
委托的任务决策层级，三级：**文件级**（决策文件职责/公共 API/依赖）、**类/功能流程级**（决策类结构/方法签名/数据流/关键算法）、**方法级**（决策输入输出契约/边界条件/错误处理/算法步骤）。级别由 [多阶段委托后端](#多阶段委托后端phased-delegation-backend) Phase 1 规划阶段分配，Phase 2 执行阶段携带至委托。级别决定 grill 提问的起始深度和需求文档的组织结构。主层 = 委托中最高未决策层级。[ProjectPlanningDelegation](#projectplanningdelegation) 和 [循环项目规划者](#循环项目规划者loop-project-plannerlpp--骨架) 流程均使用。
_Avoid_: 代码行数分级（非主要标准）、任务大小（泛义）

**主层（Primary Level）**：
委托分配的任务颗粒度级别，是 grill 提问的起始层级。主层 = 委托中最高未决策层级。上级已决策的不追问，下级自主决策的不代决。grill 从主层开始，主层决策完成后 [级别下降](../CONTEXT-grill.md) 到下一层。一个委托可贯穿多层级（[垂直切片](#垂直切片vertical-slice)），主层决定 grill 起始深度，切片覆盖主层以下所有实现工作。
_Avoid_: 默认级别、基础级别

**垂直切片（Vertical Slice）**：
一个委托贯穿从 [主层](#主层primary-level) 到方法实现的完整实现链。一个 agent 执行一个垂直切片，可跨文件-类-方法三个层级。与"水平切片"（按层切分，如先做所有文件级、再做所有类级）相对。垂直切片允许一个 agent 完成一个功能的完整实现，减少跨委托协调成本。
_Avoid_: 水平切片、层级委托（非跨层）

## 测试项目规划者

**测试要点（Test Point）**：
测试项目规划者中 Stage 1 产出的独立功能测试单元。每个测试要点对应项目中的一个独立功能，包含 1 个端到端测试 + 3-5 个压力测试或边界测试。Stage 2 以测试要点为单位发起 [CodeImplementation](#codeimplementation) 委托构建测试套件。测试要点是测试规划者的核心组织概念，类似于项目规划者中 [任务颗粒度级别](#任务颗粒度级别task-granularity-level) 对任务的组织作用。
_Avoid_: 测试用例（更细粒度）、测试场景（泛义）

**问题三分类（Issue Triage）**：
测试项目规划者 Stage 3 运行测试后对发现问题的分类机制。三类：(1) **设计/架构问题**--代码设计缺陷（如未考虑边界情况且架构难以兼容），累计加入错误汇报，不修复；(2) **低级/简单错误**--代码与需求不符且符合 [代码修改标准](#代码修改标准code-modification-criteria)（单一影响），回退 Stage 2 修复；(3) **测试套件/脚手架错误**--测试自身的问题，回退 Stage 2 重写。分类决定后续动作：前者累计汇报，后两者触发 [阶段回退](#阶段回退phase-regression)。
_Avoid_: bug 分类（泛义）、缺陷分级（ severity 分级，非动作分类）

**代码修改标准（Code Modification Criteria）**：
测试项目规划者判定原代码能否修改的标准。**可修改**：满足"单一影响"（如改一个完全兼容的字段、改一个简单逻辑流程）且代码明细与需求不符。**不可修改（需汇报）**：代码设计缺陷（如未考虑某些边界情况且架构难以兼容边界情况）。标准在 Stage 3 [问题三分类](#问题三分类issue-triage) 中用于区分"低级/简单错误"（可修）与"设计/架构问题"（不可修）。回退到 Stage 2 时，仅允许修复符合此标准的低级错误。
_Avoid_: 任意修改（无标准）、全面重构（超出单一影响范围）

**阶段回退（Phase Regression）**：
测试项目规划者中 Stage 3 到 Stage 2 的循环回退机制。与现有 [项目规划者](#projectplanningdelegation) 的线性不可逆推进不同，测试规划者的 Stage 3（`AdvanceTargetRoleId` 指向 Stage 2 Role）可回退到 Stage 2 重新执行。触发条件：Stage 3 [问题三分类](#问题三分类issue-triage) 发现低级/简单错误或测试套件错误。退出条件：无设计/架构问题 + 无低级/测试错误 + 测试符合代码需求 -> 不调 `AdvancePhase` -> `SubmitReport` 退出。循环上限由 `MaxLoopCount` 控制。
_Avoid_: 与 LPP 六阶段全循环混淆（测试规划者仅 Stage 2 ↔ Stage 3 部分循环，Stage 1 不参与循环）

**TestProjectPlanningDelegation**：
测试项目规划委托类型，交付型委托。委托表单 `TestProjectPlanningForm`：测试目标描述（`Task`）+ 测试范围（`Scope`，可选）+ 需求细则列表（`Requirements`，可选）。使用多阶段委托后端（`TestProjectPlannerBackend`），三阶段：Stage 1 分析 -> Stage 2 构建 -> Stage 3 验证，Stage 2/3 可循环回退（`MaxLoopCount=5`）。专属汇报 `TestProjectCompletionReport` + 通用汇报。由 `AdapterRole` 或 `LppReviewRole`（Phase 4 验收）发起。

**TestProjectCompletionReport**：
测试项目规划者的专属汇报类型。字段：完成状态（`Status`: success/partial/failure）+ 测试构建概述（`Summary`）+ 本次测试达到的需求列表（`TestedRequirements`）+ 测试要点列表+通过/失败状态（`TestPoints`）+ 设计/架构问题列表（`Issues`，每项含描述+严重程度+位置引用）+ 遗留问题（`RemainingIssues`，可选）。Stage 3 结束后由规划者经 `SubmitReport` 提交。

**TestPlannerAnalysisRole / TestPlannerBuildingRole / TestPlannerVerificationRole**：
测试项目规划者的三个阶段 Role，均为 `RoleDefinition` sealed 子类。`TestPlannerAnalysisRole`：Stage 1 分析，只读工具+委托工具（CodeSearch/CodeAnalysis）+`UpdatePlan`+`AdvancePhase`，无 ExecuteShell/SubmitReport。`TestPlannerBuildingRole`：Stage 2 构建，只读工具+委托工具（CodeImplementation）+`LoadAgentArchive`+`UpdatePlan`+`AdvancePhase`，无 ExecuteShell/WriteFile。`TestPlannerVerificationRole`：Stage 3 验证，只读工具+`ExecuteShell`+`UpdatePlan`+`SubmitReport`+`AdvancePhase`（回退到 Stage 2），无委托工具/WriteFile。三个 Role 共享阶段可见性。Stage 1 不参与循环，Stage 2/3 可循环回退。

**功能流程（Function Flow）**：
跨多个方法或类的完整业务流程（如"用户登录流程"涉及认证、token 生成、会话创建）。功能流程级委托覆盖一个完整流程的实现，不限于单个类。是 [任务颗粒度级别](#任务颗粒度级别task-granularity-level) 中"类/功能流程级"的一种形态。
_Avoid_: 功能模块、业务流程（泛义）

