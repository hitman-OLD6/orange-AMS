# Agent 核心流程 System 与事件驱动 Flow

## 状态

已接受（2026-07-02）

## 背景

AMS 架构骨架已完成（决策 1-97），包括上下文构建管线、AI 服务机制、工具调用体系。但 agent 核心流程的编排者（`AgentLoopModule` + `RunLoopSystem`）仍是空壳。

旧 Orange 项目用 `RunHandle`（条件判定式 while 循环 + Pause/Resume 状态机）实现 agent 主循环。ADR 0004 已决定采用事件驱动流程替代，但未细化实现。

本次 grill 需要决定：
1. 流程编排者的附着位置与 Channel 持有权属
2. if_wait/layer 机制的精确语义（原决策 62 定义不够精确）
3. ToolExecutionSystem 的执行模式（同步等待 vs fire-and-forget）
4. 控制权交换的实现方式
5. 外部交互入口

## 决策

### 1. 术语修正：loop → flow

项目内不再使用 "loop" 表达 agent 核心流程，统一用 "flow"。`AgentLoopModule` → `AgentFlowModule`，`RunLoopSystem` → `RunFlowSystem`。

### 2. 事件驱动流程 + Channel 持有权属

`Channel<FlowSignal>` 由 `AgentFlowModule` 持有（模块数据），`RunFlowSystem` 通过 Host 访问 `Reader`。`RunFlowSystem.RunAsync` 用 `await foreach` 循环，无信号时挂起等待。

### 3. RunFlowSystem 作为最终调用入口

`AgentFlowModule` 在 `AgentOptions`/`Agent` 构造函数中排最后一位（第 8 位），确保 `CreateSystems` 时其他模块的 System 都已创建。`RunFlowSystem` 直接注入 4 个强类型 System 引用（ContextBuildSystem/AiServiceSelectionSystem/ApiRequestSystem/ReplyParseSystem），不持有 ToolExecutionSystem。

### 4. if_wait/layer 语义重新定义（修订决策 62）

- **layer 改为 string**（原为 int），语义化词/短语命名，可跨回复共享
- **if_wait=false 静默结束**，不走唤醒判定（原理解为"立即唤醒"是错误的）
- **唤醒判定**：仅 if_wait=true 的 tool 完成后检查同 layer 是否全部完成
- **唤醒判定职责在 ToolExecutionSystem**（原决策 62 误放 AgentFlowModule）

### 5. ToolExecutionSystem 改 fire-and-forget

原 `ExecuteLayerAsync`（Task.WhenAll 同步等待）改为 `ExecuteLayer`（void，fire-and-forget）。每个 Handle 完成后独立判定唤醒。

### 6. 控制权交换内联

控制权交换不抽独立 System，内联在 `RunFlowSystem` 流程末尾。`ReplyParseSystem.ParseAsync` 返回 `ParseResult`（HasToolCalls/HasIfWaitTrue），`RunFlowSystem` 据此判定下一步。

### 7. DebugSystem 上帝机制

验证阶段用 `DebugSystem`（附着 AgentFlowModule）封装 `SubmitUserInput` + `RunAsync`，不考虑代码质量，作为功能原型和后续开发指导。

## 考虑的替代方案

- **条件判定式循环（旧 RunHandle 模式）**：被否决——ADR 0004 已决定，需要显式 Pause/Resume 管理，状态机复杂
- **控制权交换抽独立 System**：被否决——当前决策分支简单，内联足够；后续复杂化再抽取
- **RunFlowSystem 持有 ToolExecutionSystem 引用**：被否决——工具执行链路走 ReplyParseSystem→ToolExecutionSystem→PostSignal，不依赖倒置
- **引入 RunStopReason**：被否决——CancellationToken 贯穿全流程足够，不引入旧项目的复杂状态机

## 后果

- `AgentFlowModule` 排最后初始化，`AgentOptions` 参数顺序调整
- `ToolRegistryModule` layer 相关 API 全部 int→string
- `ToolExecutionSystem` 从同步等待改为 fire-and-forget，`ReplyParseSystem` 调用方从 await 改为直接调用
- `ReplyParseSystem.ParseAsync` 返回值从 void 改为 ParseResult
- `ContextManagerModule` 增加强类型 System 属性
- `ConversationModule` 增加 `AddUserInput` 便捷方法
- layer 可跨回复共享，不随单次执行清理——**不手动 RemoveLayer**，layer 随 agent 实例销毁，`LayerState.SignalPosted` 标记保证唤醒信号只投递一次
