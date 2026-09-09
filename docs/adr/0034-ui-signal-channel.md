# ADR 0034: UI 信号通道（UiSignal 投递模式）

**日期**: 2026-07-17

**状态**: 已接受

**影响范围**: `Ams/ui/`（桥接层 + ViewModels + MainWindow），不含内核与 Playground

**修订**: ADR 0033 Q4-C

## 背景

ADR 0033 建立了 Avalonia UI 桥接骨架，决策 Q4-C 选择"System 直驱 ViewModel，不使用 IOutputRenderer"。实现中 `AvaloniaBridgeSystem.HandleEventAsync` 经 `Dispatcher.UIThread.Post` 直接调用 `MainWindowViewModel` / `ConversationListViewModel` 的 `OnXxx` 方法，ViewModel 直接读取内核类型（`AgentRegistry.Get` / `ConversationModule.Entries` / `ParseResultEntry` / `AiStreamChunk` / `DelegationModule` / `SubAgentBackendModule`）。

此模式存在三个问题：

1. **反腐蚀层缺失**：ViewModel 直接引用内核命名空间（`Orange.Ams.Context` / `Orange.Ams.AiService`），内核类型变更直接波及 UI 层。
2. **编排逻辑集中在主 VM**：`MainWindowViewModel.OnSelectedNodeChanged` 编排"选中节点 -> 切换会话 + 加载历史 + 更新 Inspector"三步联动，子 VM 之间经主 VM 间接耦合。
3. **流式/中断状态分散**：`IsBusy` 在 `SubmitAsync` 的 `finally` 块中清除，中断逻辑散落在主 VM `Interrupt` 方法 + `ConversationListViewModel.AddNotice`，难以推理状态转换。

## 决策

### 1. UiSignal 抽象引入

桥接层从 `FlowEvent` 转换/从 UI 输入门户派生 `UiSignal`，ViewModel 只依赖 `UiSignal`，不依赖 `FlowEvent`、不读内核。

**传输机制**：
- `AvaloniaBridgeModule.SignalEmitted : event Action<UiSignal>?` -- VM 订阅入口
- `AvaloniaBridgeSystem.Emit(UiSignal)` -- 统一发射入口，经 `Dispatcher.UIThread.CheckAccess()` 判断线程后调 `Module.RaiseSignal`（直接 invoke 或 `Post`），保证 VM 收到信号时一定在 UI 线程
- VM `OnSignal(UiSignal)` 经 `switch` 模式匹配分发，无 `Dispatcher.UIThread.Post` 调用

**13 个 sealed record 子类**（均继承 `abstract record UiSignal(Guid AgentId)`，非单 agent 信号用 `Guid.Empty`）：

| 分类 | 信号 | 来源 |
|------|------|------|
| FlowEvent 转换 | `ReplyUpdatedSignal` | `ReplyReadyEvent` |
| FlowEvent 转换 | `StreamStartSignal` / `StreamChunkSignal` / `StreamEndSignal` | `StreamStartedEvent` |
| FlowEvent 转换 | `FlowIdleSignal` | `FlowIdleEvent` |
| FlowEvent 转换 | `ErrorSignal` | `FlowErrorEvent` |
| AgentRegistry 事件 | `AgentTreeChangedSignal` | `AgentRegistered` / `AgentUnregistered` |
| UI 输入门户 | `UserInputSubmittedSignal` | 门户 `Submit` |
| UI 输入门户 | `FlowInterruptedSignal` | 门户 `Interrupt` |
| UI 输入门户 | `AgentSelectedSignal` / `HistoryLoadedSignal` / `AgentInfoSignal` | 门户 `SelectAgent` |
| UI 输入门户 | `ChatItemSelectedSignal` | 门户 `SelectChatItem` |

**DTO 反腐蚀层**：内核类型 -> UI DTO 转换在桥接层完成（`BuildHistoryEntries` / `BuildReplyContent` / `BuildActiveAgentInfo` / `BuildArchivedAgentInfo` / `BuildTreeSnapshot` / `MapChunk`），DTO 不引用内核命名空间。工具参数/结果经 `UnicodeDecoder.Decode` 解码。

### 2. ADR 0033 Q4-C 修订

保留"不使用 `IOutputRenderer`"决策。将"System 直驱 ViewModel"修订为 **"System 经 UiSignal 投递 ViewModel"**：

- System 不持有 ViewModel 引用，不调 `Dispatcher.UIThread.Post(() => _viewModel.Conversation.OnXxx(...))`
- System 经 `Emit(UiSignal)` 投递信号，VM 自行订阅与分发
- 四公开 API（`Start` / `SubmitAndWaitAsync` / `WaitForCompletionAsync` / `RunAsync`）保留不动，Playground 零影响

### 3. GUI 桥接 fire-and-forget Submit 门户方法

新增非 abstract 门户方法（GUI 专属，Playground 不调）：

| 门户 | 类型 | 行为 |
|------|------|------|
| `Submit(string)` | agent 交互型 | fire-and-forget：调 `AgentFlow.SubmitUserInput` + `Emit(UserInputSubmittedSignal)`，不 await 流程完成 |
| `Interrupt()` | agent 交互型 | 取消流程级 CTS + `Emit(FlowInterruptedSignal)` |
| `SelectAgent(Guid?, bool, string?)` | 纯视图状态型 | `Emit(AgentSelectedSignal)` + 条件 `Emit(HistoryLoadedSignal)` + `Emit(AgentInfoSignal)` |
| `SelectChatItem(ChatItemViewModel)` | 纯视图状态型 | `Emit(ChatItemSelectedSignal)` |

**IsBusy 信号驱动**：`Submit` 不设 `finally` 清 `IsBusy`，由 `FlowIdleSignal` / `FlowInterruptedSignal` 到达时在主 VM `OnSignal` 中清除。中断时恢复输入框文本（`_lastSubmittedText`）。

**流程级 CTS**：`AvaloniaBridgeModule._cts`（`CreateLinkedTokenSource(externalCt)`）替代原主 VM 的 `_flowCts`，`Interrupt` 取消此 CTS 不影响应用级 CTS。

## 后果

### 已完成

| 阶段 | 内容 |
|------|------|
| 0 | `Signals/UiSignals.cs`（13 sealed record）+ `Signals/Dtos.cs`（8 DTO） |
| 1 | `AvaloniaBridgeModule`（SignalEmitted event + 4 门户 + DTO 构建）+ `AvaloniaBridgeSystem`（Emit + HandleEventAsync 转换 + BuildTreeSnapshot） |
| 2 | 主 VM 退化（OnSignal 驱动 IsBusy）+ 三子 VM 各 Initialize/Shutdown/OnSignal |
| 3 | MainWindow.axaml.cs 适配门户调用 |

### 反腐蚀层验证

ViewModels 目录：
- 无 `using Orange.Ams.Context` / `using Orange.Ams.AiService`
- 无 `AgentRegistry.Get` / `AgentRegistry.GetAll` 调用
- 无 `.GetModule<` / `.GetModules<` 调用
- 无 `FlowEvent` / `ParseResultEntry` / `AiStreamChunk` / `ChannelReader` 引用
- 无 `Dispatcher.UIThread.Post` 调用（Emit 保证 UI 线程）

### VM 零编排验证

- 主 VM 不含 `SelectedNodeChanged -> Conversation/Inspector` 的编排调用
- `OnChatItemSelected` 不存在
- 三子 VM 之间无直接方法调用
- 主 VM 对子 VM 的唯一引用是聚合属性 + `Initialize` / `Shutdown` 调用

## 相关文档

- 修订：[ADR 0033](0033-avalonia-ui-bridge.md) Q4-C
- 实现计划：[grill/ui-signal-channel-refactor/实现.md](../../grill/ui-signal-channel-refactor/实现.md)
