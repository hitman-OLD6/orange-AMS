# 核心流程术语表

AMS 架构中 agent 核心流程的术语定义。涵盖事件驱动流程、FlowSignal 体系、RunFlowSystem、控制权交换、流程步骤等。

## 事件驱动流程

**事件驱动流程（Event-Driven Flow）**：
agent 核心流程采用事件驱动模式，而非条件判定式循环。每次流程都是被信号触发启动，不是默认循环直到中断。无信号时 agent 静止。
_Avoid_: 循环（loop）、轮询循环（polling loop）、条件循环（conditional loop）

**流程信号（Flow Signal）**：
agent 核心流程模块用一个 Channel 接收所有流程相关信号。信号类型包括：用户输入、tool result 完成、Role 切换请求等。收到信号 -> 执行一次流程 -> 流程结束后由控制权交换机制决策下一步。

**FlowSignal 体系**：
抽象基类 `FlowSignal` + sealed 子类，放 `Orange.Ams` 根命名空间。信号类型：
- `UserInputSignal`--持 `string Content`（原始用户输入）
- `LayerCompleteSignal`--持 `string LayerId`。语义为"一个阻塞 layer 的所有工具已完成"--阻塞 layer 的最后一个 Handle 完成时投递（ADR 0026）。流程收到后检查 `_isFlowIdle` 判定是否触发新一轮
- `LayerIdleSignal`--持 `string LayerId`。语义为"一个异步 layer 的所有工具已完成，但不应触发新的 LLM 请求"。简化模型下仅 grill 模式 `AnswerComplete` 内部使用（通过 `SetLayerAsync` 标记 auto layer 为异步）。流程收到后：若无线程阻塞层 pending -> 回到 IDLE；若有阻塞层 pending -> 保持 WAITING_LAYER
- `RoleSwitchSignal`--持 `string TargetRoleId`（预留）
- `RetryRequestSignal`--无数据。语义为"静默重试请求"--驱动 agent 重新发起 API 请求但不向对话历史注入任何文本。由 `DelegationFlowMonitor` 在 API 请求失败重试时通过 `AgentFlowModule.RequestRetry()` 投递。`RunFlowSystem` 收到后：`_flowState == Idle` -> 设 `Running` + 进入 while 循环（不调 `AddUserInput`）；非 Idle -> 忽略（陈旧信号）。不参与归档序列化（瞬态信号）。

**静默重试（Silent Retry）**：
不向 [对话历史](../Context/CONTEXT.md) 注入任何文本的重试机制。两种路径：(1) 错误重试静默化--API 请求失败后通过 `RetryRequestSignal` 重新驱动流程，替代原 `SubmitUserInput("上一个请求失败...")` 文本注入；(2) 空回复静默重试--LLM 返回无工具调用时在 while 循环内 `continue` 重新请求，不调 `AddUserInput`，替代原提醒文本注入。静默重试的 assistant 回复保留在对话历史中（不移除），连续 assistant 消息由 API 端容忍。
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
4. **解析并转发回复内容**--`ReplyParseSystem`（附着在 ConversationModule）解析 `AiResponse` -> 构造 `ConversationRecord` 子类 + `ParseResultEntry` 追加到 `ConversationModule` -> 若有 tool_call：**写入 pending `ToolResultRecord`**（满足 API 配对） -> 调用 `ToolRegistryModule.AllocateLayer()` -> 为每个 tool_call 创建 `ToolCallHandle`（内含 TCS + 超时 CTS）注册到 `ToolRegistryModule._layers` -> 触发 `ToolExecutionSystem`（附着在 ToolRegistryModule）fire-and-forget 并发执行工具 -> `InvokeAsync` 完成后**更新** `ToolResultRecord`（pending->final） -> 通过 `Handle.TCS.SetResult` 投递结果 -> 投递 `ToolUpdateSignal`
5. **控制权交换**--阻塞默认（ADR 0026）：无工具调用 + 无未完成阻塞 layer -> FlowIdle 结束；无工具调用 + 有未完成阻塞 layer -> 等待 `LayerCompleteSignal`；有工具调用 -> 触发执行 -> 等待 `LayerCompleteSignal`。每个阻塞 layer 完成投递一次信号，触发一轮流程

## RunFlowSystem

**RunFlowSystem**：
附着在 `AgentFlowModule` 上，作为 agent 核心流程的最终调用入口，编排五步流程。`AgentFlowModule` 在 `AgentOptions`/`Agent` 构造函数中排在**最后一位**（第 8 位），确保其 `CreateSystems` 时其他模块的 System 都已创建，`RunFlowSystem` 直接注入其他 System 的强类型引用。

**RunFlowSystem 持有的强类型 System 引用**：4 个引用：
- `ContextBuildSystem`（来自 `ContextManagerModule`）--步骤 1：构建上下文
- `AiServiceSelectionSystem`（来自 `AiServiceModule`）--步骤 2a：构造 AiRequestContext
- `ApiRequestSystem`（来自 `AiServiceModule`）--步骤 2b：发送请求
- `ReplyParseSystem`（来自 `ConversationModule`）--步骤 4：解析回复

不持有 `ToolExecutionSystem`--工具执行链路走 `ReplyParseSystem`->`ToolExecutionSystem`->`AgentFlowModule.PostSignal`，不依赖倒置。

**RunFlowSystem.RunAsync 主循环**：
`await foreach (var signal in _host.Reader.ReadAllAsync(ct))` 循环，收到信号 -> `ExecuteFlowIterationAsync` -> 回到等待。由 `DebugSystem` 或未来外部桥接机制显式调用，阻塞运行直到 `CancellationToken` 取消或 Channel 关闭。

**`ExecuteFlowIterationAsync` 流程（ADR 0026 阻塞默认）**：
- `UserInputSignal` -> `_isFlowIdle == false` -> 拒绝（return，agent 繁忙）；`_isFlowIdle == true` -> 写对话历史 + `_isFlowIdle = false` -> 进入 while 循环
- `LayerCompleteSignal` -> `_isFlowIdle == true` -> 忽略（return）；`_isFlowIdle == false` -> 进入 while 循环
- `LayerIdleSignal` -> `_isFlowIdle == true` -> 忽略（return）；`_isFlowIdle == false` -> 检查 `HasPendingBlockingLayer()`：无阻塞层 -> `FlowIdleEvent` + `_isFlowIdle = true` + return；有阻塞层 -> return（保持 WAITING_LAYER）
- while 循环：构建上下文 -> 请求 API -> 解析回复 -> `PostFlowEvent(ReplyReadyEvent)` -> 控制权交换：
  - 无工具调用 + 无未完成阻塞 layer -> `PostFlowEvent(FlowIdleEvent)` + `_isFlowIdle = true` + return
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
`RunFlowSystem` 在阻塞默认机制下的三个状态：
- **IDLE**：等用户输入。`_isFlowIdle == true`。`UserInputSignal` -> 写对话历史 + `_isFlowIdle = false` -> RUNNING
- **RUNNING**：while 循环（构建上下文->请求API->解析回复）。根据解析结果转入 IDLE 或 WAITING_LAYER
- **WAITING_LAYER**：等阻塞 layer 完成信号。`_isFlowIdle == false`。`LayerCompleteSignal` -> RUNNING；`LayerIdleSignal`（grill 内部）-> 若无阻塞层 pending 则 IDLE。此状态下收到的 `UserInputSignal` 被拒绝（防止在活跃委托/工具执行期间污染上下文）

**FlowState 枚举**：
内核侧枚举，对应上述三态（`Idle`/`Running`/`WaitingLayer`），由 `RunFlowSystem` 在状态转换点显式设置并经 `AgentFlowModule` 公开只读暴露。取代原 `_isFlowIdle` bool 的隐式表达。Archived 不属于 FlowState（归档 agent 不运行流程）；UI 侧 [AgentNodeState](../../ui/Signals/Dtos.cs)（含 Archived）作为展示态从 FlowState + IsArchived 组合映射。
_Avoid_: AgentState（歧义，与 AgentNodeState 混淆）、AgentStatus（非本项目术语）

**读档后流程恢复（ADR 0027）**：
读档后流程控制按存档状态分类--存档时 agent 有两种状态：**情况1（空闲，无 pending 工具）**读档后不启动流程（不投递 `UserInputSignal`，`RunAsync` 可启动挂起）；**情况2（工具执行中，有 pending 工具）**按四类（阻塞/异步 × 非委托/委托）分类处理。恢复编排由 `ArchiveSystem.RestoreFlowStateAsync` 承担（详见 `CONTEXT.md` 读档恢复编排术语），不启动 `RunAsync`（归调用方）。信号缓冲在 Channel 保证顺序无关--恢复编排先跑（重试工具/恢复委托），`RunAsync` 后启动消费信号。阻塞 layer 重试完成投递 `LayerCompleteSignal` 唤醒流程；异步 layer 重试完成投递 `LayerIdleSignal` 回到空闲态。

**`_isFlowIdle` 去重 + 防非法输入标志**：
`RunFlowSystem` 持有的 bool 标志，双重职责：(1) 防止陈旧信号触发冗余流程；(2) 拒绝 agent 繁忙时的非法用户输入。FlowIdle 时置 true，首个 `UserInputSignal`（仅当空闲时接受）置 false。收到 `LayerCompleteSignal` 时：`_isFlowIdle == true` -> 忽略（流程已结束，信号陈旧）；`_isFlowIdle == false` -> 触发 while 循环。简化模型下同一次回复只有单个 auto layer，`LayerCompleteSignal` 投递一次即触发流程。

**ParseResult**：
`ReplyParseSystem.ParseAsync` 返回 `ParseResult`（含 `HasToolCalls`/`Entry`），确保 `RunFlowSystem` 始终持有控制权。`RunFlowSystem` 根据返回值判定：无工具调用 -> 检查是否有未完成阻塞 layer（有->WAITING_LAYER，无->FlowIdle）；有工具调用 -> 触发执行 -> WAITING_LAYER。`HasIfWaitTrue` 已删除（ADR 0024），等待状态由阻塞 layer 信号驱动（ADR 0026），不在 `ParseResult` 中。

**UserInputSignal 处理**：
`UserInputSignal` 只持原始用户输入 `string Content`。必须在 `_isFlowIdle == true` 时才接受--`_isFlowIdle == false`（agent 繁忙：活跃委托/工具执行中/等待 LLM 回复）时直接 return 拒绝。接受时：调用 `ConversationModule.AddUserInput(string)` 完成两层包装（UserRecord->UserInputEntry）并加入对话历史，同时置 `_isFlowIdle = false`。两层防卫：(1) `AgentFlowModule.SubmitUserInput` 门面层检查 `FlowSystem.IsFlowIdle` 阻止信号入 Channel；(2) `RunFlowSystem` 信号处理时二次检查。

**LayerCompleteSignal 处理**：
`LayerCompleteSignal` 携带 `LayerId`，表示一个阻塞 layer 的所有工具已完成。`RunFlowSystem` 收到后：`_isFlowIdle == true` -> 忽略；`_isFlowIdle == false` -> 触发 while 循环（进入 RUNNING）。`ToolResultRecord` 已在 `ToolExecutionSystem` 执行时更新到 `ParseResultEntry`（pending->final），`RunFlowSystem` 不额外处理。

**LayerIdleSignal 处理（简化模型下仅 grill 内部触发）**：
`LayerIdleSignal` 携带 `LayerId`，表示一个异步 layer 的所有工具已完成。简化模型下仅 grill 模式 `AnswerComplete` 通过 `SetLayerAsync` 标记 auto layer 为异步后触发。`RunFlowSystem` 收到后：`_isFlowIdle == true` -> 忽略；`_isFlowIdle == false` -> 检查 `HasPendingBlockingLayer()`：无阻塞层 pending -> `FlowIdleEvent` + `_isFlowIdle = true` + return（回到 IDLE）；有阻塞层 pending -> return（保持 WAITING_LAYER）。与 `LayerCompleteSignal` 的区别：不触发 while 循环（不发起 LLM 请求），仅回到空闲态。

**RoleSwitchSignal 处理**：
`RoleSwitchSignal` 携带 `TargetRoleId`，由 `RunFlowSystem` 调 `RoleSwitchSystem.SwitchRole()` 处理：查找 `RoleDefinition` -> `ApplyRole` 换数据 -> `ConfigSystem.Remerge` -> 设 `_isFlowIdle = false` -> return（回到 `await foreach`，等待后续 `LayerCompleteSignal` 驱动 while 循环）。**不 fall through 到 while 循环**--`RoleSwitchSignal` 总是在工具执行期间投递，后续的 `LayerCompleteSignal` 会自然驱动 while 循环，避免双重 API 请求。异常被 try-catch 捕获（`PostFlowEvent(FlowErrorEvent)` + `PostFlowEvent(FlowIdleEvent)` + `_isFlowIdle = true` + return），防止 SwitchRole 异常 crash agent。注意：`RestoreAsync` 等无后续 `LayerCompleteSignal` 的场景应使用同步 `SwitchRole` + `SubmitUserInput` 而非投递 `RoleSwitchSignal`。

## 委托驱动循环

**委托驱动循环（Delegation Driving Loop）**：
委托的子 Agent 没有外部桥接程序维护信号循环--`DelegationHandlerSystem` 充当子 Agent 的"外部程序"（控制权交换术语中的外部程序角色）。子 Agent 空闲（`FlowIdleEvent`）且未汇报时，`DelegationHandlerSystem` 注入提醒 `UserInputSignal` 重新驱动子 Agent，超过最大重试次数则强制取消 `LinkedCts` 终止。确保子 Agent LLM 回复纯文本（无工具调用）时不会死锁--控制权最终交换给父 Agent。
_Avoid_: 委托循环（歧义）、子 Agent 循环（不精确）

## CancellationToken

**CancellationToken 贯穿全流程**：
`CancellationToken` 不只是 agent 核心流程本身的中止标记，还作为 agent 流程里所有异步方法（发送 API 请求、工具执行等）的中止标记。不引入 `RunStopReason`（旧项目的复杂状态机）。

## DebugSystem

**DebugSystem 上帝机制**：
验证阶段的 "上帝机制" debug system，附着在 `AgentFlowModule` 上（与 `RunFlowSystem` 同宿主），通过 internal `PostSignal` 投递信号。基础方法：`SubmitUserInput(string)` + `public PostSignal(FlowSignal)`（上帝入口，投递任意信号）+ `RunAsync(CancellationToken)`（转发到 RunFlowSystem，直接转发 ct 不包装内部 CTS--ct 是 agent 流程内所有异步任务的统一中止标记）。测试辅助方法（供 program/测试直接调用）：`GetConversationSnapshot()` + `WaitForEntriesAsync(int, CancellationToken)` + `GetLayerState(string)` + `IsRunning`。测试机制不考虑代码质量，作为功能原型和后续开发指导--后续开发就是在这个机制加新功能，或拆分功能为独立机制。外部交互未来用专门的机制桥接，核心流程机制只管流程信号处理和 agent 流程步进。
