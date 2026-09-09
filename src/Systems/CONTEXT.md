# 核心流程术语表

AMS 架构中 agent 核心流程的术语定义。涵盖步骤机模型（现行）、事件驱动流程、FlowSignal 体系、RunFlowSystem、控制权交换、流程步骤等。

## 步骤机模型

**步骤机（Step Machine）**：
agent 核心流程的显式编排模型——流程由一系列自包含[步骤](#步骤)经 [StepResult](#stepresult) 串联，[步骤执行者](#步骤执行者)按步骤返回值推进。取代事件驱动信号体系（FlowSignal）作为唯一流程控制骨架。
_Avoid_: 状态机（暗示通用 FSM，本项目特指步骤串联）、信号驱动流程

**步骤（Step）**：
自包含的流程单位，封装一段流程逻辑 + 下一步决策。核心方法：`GlobalInitialize`（同步，agent 级一次性依赖准备）、`Validate`（同步，配置合法性）、`RunAsync`（异步，返回 StepResult）、`InterruptAsync`（异步，中断）。状态数据经[步骤执行者](#步骤执行者)共享状态对象读写，步骤间零类型耦合。
_Avoid_: 阶段（与 LPP 阶段/委托阶段冲突）

**StepResult**：
步骤 `RunAsync` 的返回值，仅表达控制流——`NextStepId`（下一步步骤标识）+ 终止标记（`NextStepId` 为空 = 流程结束）。不携带数据载荷，数据走执行者共享状态。
_Avoid_: 返回值（泛义）、控制权交换（旧术语）

**挂起步骤（Suspend Step）**：
显式的空闲态步骤——流程等待外部事件（用户输入、中止等）时停驻的步骤。其 `RunAsync` 阻塞等待外部事件，事件经门户方法由[步骤执行者](#步骤执行者)转接，收到后返回下一步。挂起步骤本身即"空闲态"的表达。
_Avoid_: 空闲态（作为状态）、等待循环

**步骤判定（Step 判定）**：
步骤实例声明的"可接受外部事件"判定方法——[步骤执行者](#步骤执行者)每次切换步骤时检查当前步骤的可接受事件集合并经回调同步外部状态（如能否输入）。判定逻辑在步骤实例，触发时机与分发在执行者。
_Avoid_: 合法性检测（与 Validate 混淆）、守卫

**活跃句柄名单（Active Handle Registry）**：
流程模块持有的本轮流程产生的待完成句柄清单，**tool 句柄与 agent 句柄分开存**（归档逻辑不同）。只记录"本轮要等的句柄 id"，句柄生命周期管理仍在 [agent 任务](../Handles/CONTEXT.md)（单一权威），流程模块不重复管理。
_Avoid_: 句柄树（AT 的句柄管理结构）

**句柄等待步骤（Handle Wait Step）**：
[挂起步骤](#挂起步骤)的一种——解析步骤产生句柄后进入，挂起等待本轮[活跃句柄名单](#活跃句柄名单)中的句柄完成。不感知句柄类型差异：tool 句柄等 TCS 置位，agent 句柄等汇报，差异封装在句柄类型内部（[TCS 独立承载](../Handles/CONTEXT.md)），步骤只 await 完成。
_Avoid_: 工具等待、委托等待（旧信号驱动语义）

**执行同步性（Execution Synchronicity）**：
步骤机下工具与委托的执行模式裁定（Q7a 裁定 a）——**不再允许自主决定异步**：tool 与子 agent 委托一律同步执行（阻塞等句柄完成）；仅主 agent 委托异步执行（[异步汇报](#异步汇报)）。原 `async_exec`（异步工具自主标记）废弃，[LayerIdleSignal](#flow事件出口) 语义随 async_exec 取消而消除。
_Avoid_: 自主异步、async_exec（已废弃）

**异步汇报（Async Report）**：
委托汇报的异步注入模型——[提交委托](../CONTEXT-delegation.md)工具**只返回"开始委托"的结果**（不再重写汇报到 tool 返回值）；子 agent 完成后汇报由 [DelegationHandlerModule](../CONTEXT-delegation.md) **模块贡献**注入父 agent 上下文。注入时机分流：
- **子 agent（不面向用户）**：阻塞委托，直接 `await` 子 agent 句柄完成（保持"所有句柄完成后才下一步"阻塞语义）
- **主 agent 非空闲态**：不显式等汇报，汇报走模块贡献**静默注入上下文**，下一轮上下文构建时呈现
- **主 agent 空闲态**：`WhenAny` 下一个 [agent 句柄](../Handles/CONTEXT.md)（任意活跃 agent 句柄完成即唤醒），处理汇报
_Avoid_: 同步汇报、阻塞式汇报（旧 D14/D15 语义）

**空闲多事件等待（Idle Multi-Event Wait）**：
主 agent [挂起步骤](#挂起步骤)空闲时的等待形态——同时等待多个事件源：外部事件（用户输入，经门户方法）与任意活跃 [agent 句柄](../Handles/CONTEXT.md)完成（异步汇报到达）。以 `WhenAny` 语义表达，任意事件先到即唤醒并转接对应下一步。
_Avoid_: 单事件等待、轮询空闲

**步骤执行者（Step Executor）**：
有状态无逻辑的流程执行机制——维护步骤配置（id→步骤）+ 共享状态 + 当前步骤引用，按 `StepResult.NextStepId` 推进流程；切换步骤时触发[步骤判定](#步骤判定)并同步外部状态。逻辑在步骤，执行者只做编排与状态持有。落地：改造 [RunFlowSystem](../Systems/CONTEXT.md) 承担执行者职责（System 持逻辑），[AgentFlowModule](../Systems/CONTEXT.md) 持有数据（步骤配置表、共享状态、当前步骤引用）。共享状态即现有模块（Conversation/ToolRegistry/Config/Role），步骤经注入的 Agent/执行者访问，不新增独立流程状态对象。
_Avoid_: 编排者、运行循环

## 流程控制操作（归档重构，2026-08-18 起裁定）

**全局停止（Global Stop / Global Prestop）**：
AT 发起的整树中止操作--[AT](../Handles/CONTEXT.md) 从主 agent 开始，经[纯句柄树](../Handles/CONTEXT.md)递归遍历全部 agent，逐 agent 调用**流程模块**的对应方法：prestop（异步版，等待当前步骤完成后归档，无损失）/ stop（同步版，抛弃当前步骤进度，有损失）。整树中止并归档；未完成句柄元数据入[自动激活列表](../CONTEXT-archive.md)。**整树终态（2026-08-18 裁定 ii）**：停止活动 + 保持存活--主 agent 回[挂起步骤](#挂起步骤)空闲（随即按 R3 触发归档），子 agent 停止活动留在内存，未完成句柄取消收尾（父侧等待观察到完成，工具结果为中止错误）。语义定位：**全局**（作用域 = 整棵句柄树），与单 agent 的[中止](#中止abort)相对。
_[阶段 4 接线 2026-08-18]_ prestop 基类默认实现 = 先 await 本步骤流程自然完成（无损失）再调 stop；挂起步骤（WaitInput/Paused）覆写为唤醒（无在途，等待挂起会死锁）。停止经[停止待定](#停止待定stop-pending)标志 + 执行者两处检查分支实现。
_[裁定 2026-08-18]_
_Avoid_: 全局中止（与单 agent 中止混淆）

**停止待定（Stop Pending）**：
[停止待定（Stop Pending）] 停止/预停止进行中的步骤间协调标志--流程模块门户（`StopCurrentStep`/`PrestopCurrentStepAsync`）设 `_stopPending`，[步骤执行者](#步骤执行者)（RunFlowSystem）两处检查分支消费后清除：① 正常推进前（当前步骤 `RunAsync` 返回后、`Resolve` 之前——prestop 自然完成路径）；② OCE 捕获分支（步骤 Stop 取消在途触发的路径，catch 顺序 硬终止→暂停→停止待定→软取消）。两分支均清标志 + 经 `EnterIdle` 回[挂起步骤](#挂起步骤)（WaitInput）投 Idle 停驻。_[阶段 4 接线 2026-08-18]_
_Avoid_: 暂停待定（暂停是独立标志 `_pausePending`，勿混）

**中止（Abort）**：
单 agent 流程中断并汇报--步骤基类第六方法（六方法：stop/prestop/pause/resume/archive/abort）。停下当前步骤 + 生成并提交**中止汇报**（向父 agent 说明情况；典型场景：子 agent 故障时用户取回控制权）+ 进入空闲步骤；可从[暂停](#暂停pause)切入（暂停态下允许中止）。中止也归档；未完成句柄不入[自动激活列表](../CONTEXT-archive.md)（进度作废、已有交代）。**适用范围（2026-08-18 裁定）：仅子 agent**--主 agent 无父无汇报对象，中断统一走[全局停止](#全局停止global-stop--global-prestop)；[暂停](#暂停pause)主/子 agent 均支持。
_[裁定 2026-08-18]_
_Avoid_: 停止（泛义）、取消（与 ct 取消混淆）

**暂停（Pause）**：
编辑安全窗口--步骤把自己的同步逻辑挂起（不再动数据）、移入流程模块挂起区、由暂停步骤替代当前步骤，同时递归触发子 agent 暂停。暂停期间允许用户修改 agent 的对话历史/模块信息，**不打断 agent 流程**（恢复后从挂起区取出原步骤继续）。目的：为用户编辑提供并发安全窗口。实现语义（Q7-a，2026-08-18）：**步骤级差异化策略**--各步骤自实现 pause 虚方法（RequestStep = 幂等取消在途请求 + 移入挂起区、恢复重发；WaitHandlesStep = 停止等待；WaitInputStep = 直接替换），严格保证暂停期间零数据改动。**传播（2026-08-18 裁定）**：暂停**自顶向下级联**--暂停 X 时递归暂停 X 的全部后代 agent（整棵子树成为编辑安全窗口）；递归实现层级见 `grill/ui-agent-pause-and-buttons/`（Q8 待定）。
_[裁定 2026-08-18]_
_Avoid_: 挂起（与挂起步骤混淆）、冻结（暗示不可恢复）

**暂停恢复（Resume）**：
仅暂停步骤实现--把挂起区里的原步骤取出并恢复执行。机制（Q8-a，2026-08-18）：**恢复 = 重新 RunAsync + 步骤幂等**--PausedStep.RunAsync 内部 await 恢复 TCS，恢复门户 set 后 PausedStep 返回 `StepResult.Next(原步骤Id)`，执行者重新调用原步骤 RunAsync；步骤自行保证幂等重入（RequestStep 重发请求、WaitHandlesStep 重建等待、WaitInputStep 暂存缓冲）。执行者推进循环零改动。**传播（2026-08-18 裁定）**：恢复**自底向上级联**--恢复处于暂停态的 Y 时，沿父链找到**暂停根 R**（最高处处于暂停态的祖先，含 Y 自身），恢复 R 并递归恢复 R 的全部后代（即恢复包含 Y 的最大暂停子树）；父链无暂停祖先时仅恢复 Y 自身子树。
_[裁定 2026-08-18]_

**单 agent 归档（Single-Agent Archive）**：
独立于全局归档的归档路径--单个 agent（主要是子 agent）自行归档，归档时**显式通知父侧**（经句柄调用链上行：子句柄归档方法 -> 父句柄，父收到子句柄元数据 HandleId + ChildArchiveId + 归档状态，更新父侧委托状态）。与全局归档（主 agent 空闲触发递归整树）并存的第二条归档触发路径。触发时机（2026-08-18 裁定）：①汇报完成后自动 ②abort 后自动 ④用户手动；**排除**"子 agent 进入空闲步骤时自动"（运行中子 agent 不应滞留空闲态--[委托驱动循环](#委托驱动循环) nag 保证）。
_[裁定 2026-08-18：通道 b + 触发 ①②④]_

## 事件驱动流程

> 本节（事件驱动流程 / FlowSignal 体系 / RunFlowSystem / 控制权交换）为**旧信号驱动模型**，已由[步骤机模型](#步骤机模型)取代（需求见 `grill/步骤机模型/`）。保留作历史追溯，新代码不再使用。

**事件驱动流程（Event-Driven Flow）**：
agent 核心流程采用事件驱动模式，而非条件判定式循环。每次流程都是被信号触发启动，不是默认循环直到中断。无信号时 agent 静止。
_Avoid_: 循环（loop）、轮询循环（polling loop）、条件循环（conditional loop）

**流程信号（Flow Signal）**：
agent 核心流程模块用一个 Channel 接收所有流程相关信号。信号类型包括：用户输入、tool result 完成、Role 切换请求等。收到信号 -> 执行一次流程 -> 流程结束后由控制权交换机制决策下一步。

**FlowSignal 体系**：
抽象基类 `FlowSignal` + sealed 子类，放 `Orange.Ams` 根命名空间。信号类型：
- `UserInputSignal`--持 `string Content`（原始用户输入）
- `LayerCompleteSignal`--持 `string LayerId`。语义为"一个阻塞 layer 的所有工具已完成"--阻塞 layer 的最后一个 Handle 完成时投递（ADR 0026）。流程收到后检查 `FlowState` 判定是否触发新一轮
- `LayerIdleSignal`--持 `string LayerId`。语义为"一个异步 layer 的所有工具已完成，但不应触发新的 LLM 请求"。简化模型下曾仅 grill 模式 `AnswerComplete` 内部使用（通过 `SetLayerAsync` 标记 auto layer 为异步）。_[归档重构 2026-08-18]_ `SetLayerAsync`/`LayerIdleSignal` 已删除（步骤机 R11：grill 时序改由 await 保证）。流程收到后：若无线程阻塞层 pending -> 回到 IDLE；若有阻塞层 pending -> 保持 WAITING_LAYER
- `RoleSwitchSignal`--持 `string TargetRoleId`（预留）
- `RetryRequestSignal`--无数据。语义为"静默重试请求"--驱动 agent 重新发起 API 请求但不向对话历史注入任何文本。由 `DelegationFlowMonitor` 在 API 请求失败重试时通过 `AgentFlowModule.RequestRetry()` 投递。`RunFlowSystem` 收到后：`_flowState == Idle` -> 设 `Running` + 进入 while 循环（不调 `AddUserInput`）；非 Idle -> 忽略（陈旧信号）。不参与归档序列化（瞬态信号）。

**静默重试（Silent Retry）**：
不向 [对话历史](../Context/CONTEXT.md) 注入任何文本的重试机制。三种路径：(1) 错误重试静默化--API 请求失败后通过 `RetryRequestSignal` 重新驱动流程，替代原 `SubmitUserInput("上一个请求失败...")` 文本注入；(2) 空回复静默重试--LLM 返回无工具调用时在 while 循环内 `continue` 重新请求，不调 `AddUserInput`，替代原提醒文本注入；(3) UI 空输入续跑--用户在对话末尾为 User/ToolCall 时无输入发送，经 `AgentFlowModule.RequestRetry()` 重新驱动流程（不写历史），用于修改对话历史后的无损续跑。静默重试的 assistant 回复保留在对话历史中（不移除），连续 assistant 消息由 API 端容忍。
_Avoid_: 无文本重试（不精确）、透明重试（歧义）

**Channel 持有权属**：
`Channel<FlowSignal>` 由 `AgentFlowModule` 持有（模块数据），提供 `PostSignal(FlowSignal)`（internal）写入方法 + `Reader` 属性暴露给 System。`RunFlowSystem` 通过 Host（AgentFlowModule）访问 `Reader`。符合 AMS 核心原则--模块持有数据，System 承载逻辑。

## 流程事件出口

**流程事件（Flow Event）**：
核心流程产生的对外通知事件，经 DataFlow 广播给桥接模块消费。核心流程产生事件是自然行为（类似日志出口），不感知谁消费。与 FlowSignal（输入信号，驱动流程）方向相反--FlowEvent 是输出通知，不驱动流程。

**FlowEvent 体系**：
抽象基类 `FlowEvent` + sealed 子类，放 `Orange.Ams` 根命名空间。事件类型：
- `ReplyReadyEvent`--持 `ParseResultEntry`（引用，非拷贝），核心流程每轮回复解析完成后发出
- `FlowIdleEvent`--无数据单例（`FlowIdleEvent.Instance`），一次用户输入触发的完整流程（含自循环）结束时发出。触发条件：无工具调用时立即发出；有工具调用时等待层表条件满足后发出。确保工具结果已写入对话历史后才空闲，避免下一轮请求缺少 tool_result。

**DataFlow 广播权属**：
`Dataflow<FlowEvent>`（多消费者广播）由 `AgentFlowModule` 持有（模块数据），提供 `PostFlowEvent(FlowEvent)`（internal）写入方法 + 供桥接 System 订阅的机制。`RunFlowSystem` 步骤 4 解析回复后调用 `_host.PostFlowEvent(new ReplyReadyEvent(parseEntry))`，步骤 5 判定流程结束时调用 `_host.PostFlowEvent(FlowIdleEvent.Instance)`。RunFlowSystem 不持有桥接 System 引用，只通知宿主模块。多消费者支持多个桥接模块并存（如命令行 + 存档监听器）。

**持久化兼容（断点）**：
DataFlow 的 Channel 链接需要持久化兼容方案--定义特定类包裹 Channel，在 agent 从存档重建时生成 Channel。此为未来断点，当前不实现，记录于 CONTEXT-MAP。

## 一次流程

**一次流程（Flow Iteration）**：
agent 核心流程的完整执行过程，包含五个步骤：1.构建上下文 -> 2.发送请求 -> 3.接收回复 -> 4.解析并转发回复内容 -> 5.控制权交换机制决策下一步。一次流程在控制权交换机制决策后自然结束，无需显式 Pause。

**流程步骤（Flow Steps）**：
一次流程的五个步骤：
1. **构建上下文**--`ContextBuildSystem`（附着在上下文管理模块）构建上下文容器 -> 产出 `AiRequest`（含可见工具集，由 `ContextAdapter` 从 `ToolRegistrySystem` 拉取并序列化）
2. **发送请求**--`AiServiceSelectionSystem`（附着在 AiServiceModule）访问各模块数据 -> 构造 `AiRequestContext`；`ApiRequestSystem`（附着在 AiServiceModule）接收 `AiRequestContext` + `AiRequest` -> 按优先级发送
3. **接收回复**--`ApiRequestSystem` 获得 `AiResponse`
4. **解析并转发回复内容**--`ReplyParseSystem`（附着在 ConversationModule）解析 `AiResponse` -> 构造 `ConversationRecord` 子类 + `ParseResultEntry` 追加到 `ConversationModule` -> 若有 tool_call：**写入 pending `ToolResultRecord`**（满足 API 配对） -> 调用 `ToolRegistryModule.AllocateLayer()` -> 为每个 tool_call 创建 `ToolCallHandle`（内含 TCS + 超时 CTS）注册到 `ToolRegistryModule._layers` -> 触发 `ToolExecutionSystem`（附着在 ToolRegistryModule）fire-and-forget 并发执行工具 -> `InvokeAsync` 完成后**更新** `ToolResultRecord`（pending->final） -> 通过 `Handle.TCS.SetResult` 投递结果 -> 阻塞 layer 全部 Handle 完成时投递 `LayerCompleteSignal`（异步 layer 投递 `LayerIdleSignal`）
5. **控制权交换**--阻塞默认（ADR 0026）：无工具调用 + 无未完成阻塞 layer -> FlowIdle 结束；无工具调用 + 有未完成阻塞 layer -> 等待 `LayerCompleteSignal`；有工具调用 -> 触发执行 -> 等待 `LayerCompleteSignal`。每个阻塞 layer 完成投递一次信号，触发一轮流程

## RunFlowSystem

**RunFlowSystem**：
附着在 `AgentFlowModule` 上，作为 agent 核心流程的最终调用入口，编排五步流程。`AgentFlowModule` 在 `AgentOptions`/`Agent` 构造函数中排在**最后一位**（第 11 位，共 11 个核心/框架模块），确保其 `CreateSystems` 时其他模块的 System 都已创建，`RunFlowSystem` 直接注入其他 System 的强类型引用。

**RunFlowSystem 持有的强类型 System 引用**：5 个引用：
- `ContextBuildSystem`（来自 `ContextManagerModule`）--步骤 1：构建上下文
- `AiServiceSelectionSystem`（来自 `AiServiceModule`）--步骤 2a：构造 AiRequestContext
- `ApiRequestSystem`（来自 `AiServiceModule`）--步骤 2b：发送请求
- `ReplyParseSystem`（来自 `ConversationModule`）--步骤 4：解析回复
- `RoleSwitchSystem`（来自 `RoleModule`）--Role 切换信号处理

不持有 `ToolExecutionSystem`--工具执行链路走 `ReplyParseSystem`->`ToolExecutionSystem`->`AgentFlowModule.PostSignal`，不依赖倒置。

**RunFlowSystem.RunAsync 主循环**：
`await foreach (var signal in _host.Reader.ReadAllAsync(ct))` 循环，收到信号 -> `ExecuteFlowIterationAsync` -> 回到等待。由 `DebugSystem` 或未来外部桥接机制显式调用，阻塞运行直到 `CancellationToken` 取消或 Channel 关闭。

**`ExecuteFlowIterationAsync` 流程（ADR 0026 阻塞默认）**：
- `UserInputSignal` -> `_flowState != FlowState.Idle` -> 拒绝（return，agent 繁忙）；`_flowState == FlowState.Idle` -> 写对话历史 + 置 Running -> 进入 while 循环
- `LayerCompleteSignal` -> `_flowState == FlowState.Idle` -> 忽略（return，陈旧信号）；非 Idle -> 进入 while 循环
- `LayerIdleSignal` -> `_flowState == FlowState.Idle` -> 忽略（return）；非 Idle -> 检查 `HasPendingBlockingLayer()`：无阻塞层 -> `FlowIdleEvent` + 置 Idle + return；有阻塞层 -> return（保持 WAITING_LAYER）
- while 循环：构建上下文 -> 请求 API -> 解析回复 -> `PostFlowEvent(ReplyReadyEvent)` -> 控制权交换：
  - 无工具调用 + 无未完成阻塞 layer -> `PostFlowEvent(FlowIdleEvent)` + 置 Idle + return
  - 无工具调用 + 有未完成阻塞 layer -> return（WAITING_LAYER）
  - 有工具调用 -> 触发工具执行 -> return（WAITING_LAYER）

## 控制权交换

**控制权交换内联**：
控制权交换不是独立 System，而是 `RunFlowSystem` 流程末尾的内联判定逻辑。`await foreach` 天然实现"无信号时静止"--Channel 无数据时挂起等待。**核心流程不主动等待用户输入**--用户输入循环由外部程序维护，通过 `UserInputSignal` 投递自然唤醒 agent。流程末尾的判定决定"本轮结束后回到 `await foreach` 挂起"或"等待 layer 完成信号"。

**简化阻塞模型（取代 ADR 0026 多 layer 并发模型）**：
`ReplyParseSystem` 解析回复后，`RunFlowSystem` 的控制权交换判定：
- **无工具调用 + 无未完成阻塞 layer** -> `FlowIdleEvent` + return（流程结束，回到 `await foreach`）
- **无工具调用 + 有未完成阻塞 layer** -> return（不 FlowIdle，回 `await foreach` 等 `LayerCompleteSignal`）
- **有工具调用** -> 触发工具执行 -> return（回 `await foreach` 等 `LayerCompleteSignal`）

简化模型：layer 参数不再注入工具 schema，同一次回复的所有 tool_call 共享同一 auto layer。所有 Handle 完成后投递一次 `LayerCompleteSignal` 触发新一轮。`async_exec` 工具已封存。`LayerIdleSignal` 保留供 grill 模式 `AnswerComplete` 内部使用。

**流程状态（Flow State）**：
`RunFlowSystem` 在阻塞默认机制下的三个状态（对应 [FlowState 枚举](#flowstate-枚举)）：
- **IDLE**：等用户输入。`FlowState == Idle`。`UserInputSignal` -> 写对话历史 + 置 Running -> RUNNING
- **RUNNING**：while 循环（构建上下文->请求API->解析回复）。根据解析结果转入 IDLE 或 WAITING_LAYER
- **WAITING_LAYER**：等阻塞 layer 完成信号。`FlowState == WaitingLayer`。`LayerCompleteSignal` -> RUNNING；`LayerIdleSignal`（grill 内部）-> 若无阻塞层 pending 则 IDLE。此状态下收到的 `UserInputSignal` 被拒绝（防止在活跃委托/工具执行期间污染上下文）

**FlowState 枚举**：
内核侧枚举，对应上述三态（`Idle`/`Running`/`WaitingLayer`），由 `RunFlowSystem` 在状态转换点显式设置（`_flowState` 字段）并经 `AgentFlowModule` 公开只读暴露（`FlowState` 属性）。取代原 `_isFlowIdle` bool 的隐式表达。Archived 不属于 FlowState（归档 agent 不运行流程）；UI 侧 [AgentNodeState](../../ui/Signals/Dtos.cs)（含 Archived）作为展示态从 FlowState + IsArchived 组合映射。
_Avoid_: AgentState（歧义，与 AgentNodeState 混淆）、AgentStatus（非本项目术语）

**读档后流程恢复（ADR 0027）**：
读档后流程控制按存档状态分类--存档时 agent 有两种状态：**情况1（空闲，无 pending 工具）**读档后不启动流程（不投递 `UserInputSignal`，`RunAsync` 可启动挂起）；**情况2（工具执行中，有 pending 工具）**按四类（阻塞/异步 × 非委托/委托）分类处理。恢复编排由 `AgentHandle.Restore()` 承担（经根句柄触发，Q6:b 静态编排已删除），不启动 `RunAsync`（归调用方）。信号缓冲在 Channel 保证顺序无关--恢复编排先跑（重试工具/恢复委托），`RunAsync` 后启动消费信号。阻塞 layer 重试完成投递 `LayerCompleteSignal` 唤醒流程；异步 layer 重试完成投递 `LayerIdleSignal` 回到空闲态。

**FlowState 去重 + 防非法输入标志**：
`RunFlowSystem` 持有的 `_flowState` 字段，双重职责：(1) 防止陈旧信号触发冗余流程；(2) 拒绝 agent 繁忙时的非法用户输入。Idle 时置 `FlowState.Idle`，首个 `UserInputSignal`（仅当空闲时接受）置 Running。收到 `LayerCompleteSignal` 时：`_flowState == FlowState.Idle` -> 忽略（流程已结束，信号陈旧）；非 Idle -> 触发 while 循环。简化模型下同一次回复只有单个 auto layer，`LayerCompleteSignal` 投递一次即触发流程。

**ParseResult**：
`ReplyParseSystem.ParseAsync` 返回 `ParseResult`（含 `HasToolCalls`/`Entry`），确保 `RunFlowSystem` 始终持有控制权。`RunFlowSystem` 根据返回值判定：无工具调用 -> 检查是否有未完成阻塞 layer（有->WAITING_LAYER，无->FlowIdle）；有工具调用 -> 触发执行 -> WAITING_LAYER。`HasIfWaitTrue` 已删除（ADR 0024），等待状态由阻塞 layer 信号驱动（ADR 0026），不在 `ParseResult` 中。

**UserInputSignal 处理**：
`UserInputSignal` 只持原始用户输入 `string Content`。必须在 `_flowState == FlowState.Idle` 时才接受--`_flowState != FlowState.Idle`（agent 繁忙：活跃委托/工具执行中/等待 LLM 回复）时直接 return 拒绝。接受时：暂存待发输入，调用 `ConversationModule.AddUserInput(string)` 完成两层包装（UserRecord->UserInputEntry）并加入对话历史，同时置 Running。两层防卫：(1) `AgentFlowModule.SubmitUserInput` 门面层检查 `FlowSystem.IsFlowIdle` 阻止信号入 Channel；(2) `RunFlowSystem` 信号处理时二次检查。

**LayerCompleteSignal 处理**：
`LayerCompleteSignal` 携带 `LayerId`，表示一个阻塞 layer 的所有工具已完成。`RunFlowSystem` 收到后：`_flowState == FlowState.Idle` -> 忽略（陈旧信号）；非 Idle -> 触发 while 循环（进入 RUNNING）。`ToolResultRecord` 已在 `ToolExecutionSystem` 执行时更新到 `ParseResultEntry`（pending->final），`RunFlowSystem` 不额外处理。

**LayerIdleSignal 处理（简化模型下仅 grill 内部触发）**：
`LayerIdleSignal` 携带 `LayerId`，表示一个异步 layer 的所有工具已完成。简化模型下曾仅 grill 模式 `AnswerComplete` 通过 `SetLayerAsync` 标记 auto layer 为异步后触发。_[归档重构 2026-08-18]_ `SetLayerAsync`/`LayerIdleSignal` 已删除（步骤机 R11：grill 时序改由 await 保证），本节保留为历史追溯。`RunFlowSystem` 收到后：`_flowState == FlowState.Idle` -> 忽略；非 Idle -> 检查 `HasPendingBlockingLayer()`：无阻塞层 pending -> `FlowIdleEvent` + 置 Idle + return（回到 IDLE）；有阻塞层 pending -> return（保持 WAITING_LAYER）。与 `LayerCompleteSignal` 的区别：不触发 while 循环（不发起 LLM 请求），仅回到空闲态。

**RoleSwitchSignal 处理**：
`RoleSwitchSignal` 携带 `TargetRoleId`，由 `RunFlowSystem` 调 `RoleSwitchSystem.SwitchRole()` 处理：查找 `RoleDefinition` -> `ApplyRole` 换数据 -> `ConfigSystem.Remerge` -> 置 Running -> return（回到 `await foreach`，等待后续 `LayerCompleteSignal` 驱动 while 循环）。**不 fall through 到 while 循环**--`RoleSwitchSignal` 总是在工具执行期间投递，后续的 `LayerCompleteSignal` 会自然驱动 while 循环，避免双重 API 请求。异常被 try-catch 捕获（`PostFlowEvent(FlowErrorEvent)` + `PostFlowEvent(FlowIdleEvent)` + 置 Idle + return），防止 SwitchRole 异常 crash agent。注意：`RestoreAsync` 等无后续 `LayerCompleteSignal` 的场景应使用同步 `SwitchRole` + `SubmitUserInput` 而非投递 `RoleSwitchSignal`。

## 委托驱动循环

**委托驱动循环（Delegation Driving Loop）**：
_[已收编（阶段6，2026-08-21）]_：`DelegationFlowMonitor` 已废弃删除，其职责收编进[步骤机模型](#步骤机模型)——正常空闲计数/nag 并入 [ParseStep](#步骤step)（纯文本空回复计数 + `SubmitSystemInput` nag，达阈值 3/5 分流：宽限期内仅 nag、非宽限期写 Failure 汇报自然收敛），错误退避重试并入 [RunFlowSystem](#runflowsystem) 软取消/异常 catch 分支（`errorRetryCount` + 2s/4s/8s 退避 + `RequestRetry`，达 3 写 Failure 汇报 + 终止）。原「DelegationFlowMonitor 充当子 agent 外部程序注入提醒 + 超限取消 LinkedCts」由步骤机自驱替代。
_Avoid_: 委托循环（歧义）、子 Agent 循环（不精确）

## CancellationToken

**CancellationToken 贯穿全流程**：
`CancellationToken` 不只是 agent 核心流程本身的中止标记，还作为 agent 流程里所有异步方法（发送 API 请求、工具执行等）的中止标记。不引入 `RunStopReason`（旧项目的复杂状态机）。

## DebugSystem

**DebugSystem 上帝机制**：
验证阶段的 "上帝机制" debug system，附着在 `AgentFlowModule` 上（与 `RunFlowSystem` 同宿主），通过 internal `PostSignal` 投递信号。基础方法：`SubmitUserInput(string)` + `public PostSignal(FlowSignal)`（上帝入口，投递任意信号）+ `RunAsync(CancellationToken)`（转发到 RunFlowSystem，直接转发 ct 不包装内部 CTS--ct 是 agent 流程内所有异步任务的统一中止标记）。测试辅助方法（供 program/测试直接调用）：`GetConversationSnapshot()` + `WaitForEntriesAsync(int, CancellationToken)` + `GetLayerState(string)` + `IsRunning`。测试机制不考虑代码质量，作为功能原型和后续开发指导--后续开发就是在这个机制加新功能，或拆分功能为独立机制。外部交互未来用专门的机制桥接，核心流程机制只管流程信号处理和 agent 流程步进。
