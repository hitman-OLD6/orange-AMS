# 桥接层术语表

AMS 架构中桥接层（第四类模块）的术语定义。涵盖桥接模块、桥接 System、FlowEvent 体系、Dataflow 广播、IOutputRenderer 等。

## 桥接模块（第四类模块）

**桥接模块（Bridge Module）**：
agent 与外界（命令行/GUI/嵌入应用/存档等）的交互反腐蚀层，是核心流程的外延。运行时动态注入（不在 `AgentOptions` 构造时绑定），由应用（Playground/宿主程序）向 agent 挂载。双重身份：对内是 agent 的桥接模块（注册到 agent 容器，与普通模块注册方式一致），对外是外部程序操作 agent 的句柄和接口。依赖抽象通讯协议（Dataflow 广播）与核心流程通讯。agent 不感知桥接模块数量，可挂载多个。
_Avoid_: 交互模块（interaction module，此名专指未来可能的核心内交互机制）、宿主模块（host module）

**BridgeModuleBase**：
桥接模块的基类，与 `CoreModuleBase` / `FrameworkModuleBase` 平行。第四类模块的专属基类，明确桥接模块的分类身份。`Agent.RegisterBridgeModule` 约束参数类型为 `BridgeModuleBase`，编译期保证只有桥接模块能挂载。

**模块四层分类**：
模块分为核心模块、框架模块、普通模块、桥接模块四类。核心模块是 agent 身份，框架模块是框架基础设施，普通模块是业务数据载体，桥接模块是外界交互反腐蚀层。四类模块注册方式一致（注册到 agent 容器），区别在于生命周期和职责：核心/框架模块构造时绑定，普通模块运行时按需注册，桥接模块运行时由应用动态挂载。

## 挂载机制

**RegisterBridgeModule**：
Agent 的 public 方法，供外部应用挂载桥接模块。与 `RegisterCoreFrameworkModule` 类似，内部：设置 Owner + 加入容器 + 调用 `CreateSystems`。桥接 System 在 `CreateSystems` 时自行建立 Dataflow 链接。

## FlowEvent 体系

**流程事件（Flow Event）**：
核心流程产生的对外通知事件，经 Dataflow 广播给桥接模块消费。核心流程产生事件是自然行为（类似日志出口），不感知谁消费。与 FlowSignal（输入信号，驱动流程）方向相反——FlowEvent 是输出通知，不驱动流程。

**FlowEvent 类型**：
抽象基类 `FlowEvent` + sealed 子类，放 `Orange.Ams` 根命名空间：
- `ReplyReadyEvent`——持 `ParseResultEntry`（引用，非拷贝），核心流程每轮回复解析完成后发出
- `FlowIdleEvent`——无数据单例（`FlowIdleEvent.Instance`），一次用户输入触发的完整流程（含自循环）结束时发出。触发条件：`!parseResult.HasIfWaitTrue`
- `FlowErrorEvent`——持 `Exception`，流程异常时发出，为后续 agent 级错误重试铺路
- `StreamStartedEvent`——持 `ChannelReader<AiStreamChunk>`，`ApiRequestSystem` 流式开始时发出，桥接层从 Reader 读取 chunk 增量渲染

## Dataflow 广播

**Dataflow 广播权属**：
`BroadcastBlock<FlowEvent>`（TPL Dataflow 多消费者广播）由 `AgentFlowModule` 持有（模块数据），提供 `PostFlowEvent(FlowEvent)`（internal）写入方法。`RunFlowSystem` 步骤 4 解析回复后发出 `ReplyReadyEvent`，步骤 5 判定流程结束时发出 `FlowIdleEvent`，异常时发出 `FlowErrorEvent` + `FlowIdleEvent`。RunFlowSystem 不持有桥接 System 引用，只通知宿主模块。

**BroadcastBlock**：
TPL Dataflow 的广播块，天然支持多消费者——每个链接的目标都能收到所有消息，保序（FIFO）。多个桥接模块可同时订阅同一个 BroadcastBlock。

**数据流管道**：
`RunFlowSystem → AgentFlowModule.BroadcastBlock → LinkTo → BridgeSystem.ActionBlock → IOutputRenderer`

## BridgeSystem

**BridgeSystem**：
附着在桥接模块上的 System，承载事件循环逻辑。内部创建 `ActionBlock<FlowEvent>`（默认 `MaxDegreeOfParallelism = 1`，串行处理），在 `CreateSystems` 时通过 `BroadcastBlock.LinkTo(actionBlock)` 建立数据流管道。事件处理为 async（`HandleEventAsync`）：`StreamStartedEvent` → `OnStreamStart` + `await foreach` 读取 chunk + `OnStreamEnd`（Done 时 break，异常静默由 `FlowErrorEvent` 处理）；`ReplyReadyEvent` → 调用 renderer 渲染；`FlowIdleEvent` → 设置内部 TCS；`FlowErrorEvent` → 调用 renderer 渲染错误。ActionBlock 串行保证 `StreamStartedEvent` 的 async 读取完成后才处理后续 `ReplyReadyEvent`。

**串行保序语义**：
BroadcastBlock 保序 + ActionBlock 串行 = `SubmitAndWaitAsync` 的 TCS 在 FlowIdleEvent 处理完后 SetResult，保证 Playground 拿到控制权时所有 ReplyReadyEvent 输出已完成。

## BridgeModule 公开 API

**Start(ct)**：
非阻塞启动核心流程（`RunFlowSystem.RunAsync`）+ 事件循环为后台任务，立即返回。

**SubmitAndWaitAsync(string input, ct)**：
投递用户输入（`Owner.AgentFlow.SubmitUserInput`）+ 等待 FlowIdleEvent（内部 TCS）。合并提交 + 等待为一个方法，Playground 退化为纯输入循环。

**WaitForCompletionAsync(ct)**：
等待所有后台任务结束。

**RunAsync(ct)**：
便捷方法 = `Start(ct)` + `await WaitForCompletionAsync(ct)`。阻塞直到 ct 取消或 Channel 关闭。

## IOutputRenderer

**IOutputRenderer**：
输出渲染抽象接口，接收 `ParseResultEntry`，自己决定展示逻辑。桥接 System 只编排"何时展示"，renderer 负责"如何展示"。流式渲染三方法：`OnStreamStart()`/`OnStreamChunk(AiStreamChunk)`/`OnStreamEnd()`，桥接 System 在 `StreamStartedEvent` 到达时调用。

**ConsoleOutputRenderer**：
`IOutputRenderer` 的 Console 实现，Playground 注入。从 `ParseResultEntry` 提取 assistant content + tool calls，格式化输出到 Console。流式模式下用 `_contentStreamed` 标志避免 `RenderReply` 重复输出 content（思考/正文已通过 `OnStreamChunk` 增量渲染），工具调用始终通过 `RenderReply` 输出（显示顺序：思考 → 正文 → 工具调用）。未来 GUI renderer 只需换实现。

**构造函数注入**：
`IOutputRenderer` 通过 `BridgeModule` 构造函数注入（fail-fast）。`new BridgeModule(new ConsoleOutputRenderer())`。

## 输入门户

**门户方法（Portal Method）**：
桥接层对外的 UI 输入入口，是 UI 层向桥接层发起操作的唯一通道。分两类：(1) **agent 交互型**--触发或控制 agent 流程（如提交用户输入、中断流程）；(2) **纯视图状态型**--不涉及 agent 流程但需读取内核数据（如选中 agent 节点、选中对话条目）。门户方法内部读内核、封装数据、发射 [UI 信号](#ui-信号层)，VM 不经门户直接读内核。门户方法与 UI 信号构成桥接层的双向接口：门户方法=输入，UI 信号=输出。

**AgentFlowModule.SubmitUserInput**：
`AgentFlowModule` 新增的 public 方法，内部 `PostSignal(new UserInputSignal(content))`。桥接模块通过 `Owner.AgentFlow.SubmitUserInput(input)` 投递用户输入。反腐蚀层不暴露 `FlowSignal` 体系（内核细节）。`PostSignal` 保持 internal，仅供内核机制使用。属 agent 交互型门户方法。

## UI 信号层

**UI 信号（UiSignal）**：
桥接层向 UI 层投递的更新信号，是 UI 更新的唯一触发点。两个来源：(1) 桥接层从**流程事件**（FlowEvent）转换/派生；(2) **UI 输入**经桥接**门户方法**触发产生。ViewModel 只依赖 UiSignal 类型，不依赖 FlowEvent 也不直接读内核类型（AgentRegistry/模块数据等）。桥接层是 FlowEvent -> UiSignal 的转换器 + UI 输入 -> UiSignal 的发射器，即流程事件与 UI 信号之间的中转站。

与 FlowEvent 的关系：FlowEvent 是内核流程的输出通知（桥接层消费），UiSignal 是桥接层面向 UI 的输出信号（VM 消费）。方向链：`内核流程 -> FlowEvent -> 桥接层转换 -> UiSignal -> VM 订阅 -> UI 更新`，以及 `UI 输入 -> 桥接门户方法 -> UiSignal -> VM 订阅 -> UI 更新`。

_Avoid_: 把 FlowEvent 直接投递给 VM（违反反腐蚀层，FlowEvent 持内核类型）；VM 直接读内核数据（AgentRegistry.Get / 模块遍历，违反反腐蚀层）；VM 间直接方法调用编排 UI 更新（绕过信号通道）

## 流程状态监视器

**流程监视器模块（FlowMonitorModule）**：
运行时注入主 agent 的模块（由桥接层或宿主程序挂载，非 `AgentOptions` 构造时绑定）。持 `FlowMonitorSystem`，维护 agent 状态树（[流程监视器树](#流程监视器树)）。树构建逻辑从桥接层 `BuildTreeSnapshot()` 移植至此。桥接层通过门户方法从该模块拉取状态树快照，转换为 DTO 供 UI 消费。仅主 agent 挂载此模块。
_Avoid_: 流程监控模块（"监控"暗示主动 push，实际为懒拉取）

**流程监视器树（Flow Monitor Tree）**：
`FlowMonitorSystem` 维护的持久树状结构，覆盖主 agent 的所有后代 agent。每个节点引用父节点和子节点，持有对应 agent 的 [FlowState](../Systems/CONTEXT.md)（单向懒拉取自 `RunFlowSystem`）。树结构在 `AgentRegistry` 注册/注销事件时更新；节点状态在树快照被请求时从各 agent 的 `RunFlowSystem` 拉取。归档节点无活跃 `RunFlowSystem`，状态为静态 Archived。**归档子树不可变**：父 agent 归档后子 agent 一定也归档，归档子树从存档 JSON 构建一次后可缓存，不再变化。

**脏标记触发器（Dirty Marker Trigger）**：
桥接层保留 per-agent `EventBlock` 订阅，但不再从 `FlowEvent` 推断 per-agent 状态。任何 `FlowEvent` 到达时标记树已脏，触发从 `FlowMonitorModule` 拉取整树快照并推送 `AgentTreeChangedSignal` 给 UI。事件订阅降级为纯拉取时机触发器，不做状态推断。取代原 `_agentStates` 字典 + `AgentStateChangedSignal` 离散状态推断逻辑。

## 持久化兼容（断点）

Dataflow 的 Channel 链接需要持久化兼容方案——定义特定类包裹 Channel，在 agent 从存档重建时生成 Channel。当前不实现，待归档/读档方案设计时一并处理。记录于 CONTEXT-MAP。
