# UI 术语表

AMS Avalonia 桌面 UI（`Ams/ui`）的术语定义。涵盖三栏信息架构下的展示形态与视觉体系术语。

## 混合日志流（Mixed Log Stream）

**混合日志流（Mixed Log Stream）**：
中栏对话展示形态。对话条目（用户输入、助手回复）与系统条目（工具调用、上下文更新、历史压缩、错误等）按时间序混排于同一滚动列表，不按角色分栏、不用聊天气泡。为 ADR 0033 决策 7（三栏信息架构）下 S6 骨架的实现形态，代码见 `ConversationListViewModel` 与 `MainWindowViewModel.ChatItems`。UI 视觉改动必须保持该形态，不得改为气泡式或按角色分栏。
_Avoid_: 气泡式对话（bubble chat，非本项目形态）、消息列表（message list，泛义）

## 关联术语（定义归他处）

- **Agent 三状态（Active/Idle/Archived）**：定义见 [CONTEXT-archive.md](../src/CONTEXT-archive.md)「Agent 三状态」，枚举见 `Signals/Dtos.cs` 的 `AgentNodeState`。
- **委托**：领域概念（agent 间委托-汇报机制）；C# 语言层面的委托类型（`Func<>`/`Action<>`）用 **CSDelegate**，不用「委托」。

## Change Log

- 2026-07-19：创建。定义「混合日志流」（grill/ui-visual-polish 需求 grill 裁定：原需求草稿引用「ADR S7」有误，ADR 0033 的 S7 为编辑策略框架，该形态实为决策 7 三栏架构下 S6 的代码现状）。
