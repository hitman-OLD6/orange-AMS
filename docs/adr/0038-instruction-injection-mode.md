# ADR 0038: 指令注入模式（Instruction Injection Mode）

- 状态：已接受
- 日期：2026-07-31

## 背景与问题

grill 模式的临时父 Agent（`GrillAnswererRole`）和验收者 Agent（`GrillReviewerRole`）存在提示词约束力不强、与指令模块冲突、叠加原 agent 上下文占用导致指令遵循低的问题。需求与决策记录见 `grill/临时agent指令遵循强化/`。

根因：

1. **提示词约束力不强**：PromptText 为软约束自然语言，关键硬约束（AnswerComplete 同轮、禁止纯文本）埋在文档后部。
2. **与指令模块冲突**：`InstructionModule.IsActive=false` 一刀切关闭全部基础指令（回复格式/工具纪律/文件窗口规范），而 PromptText 仍引用这些概念，语义断裂；深拷贝的父历史行为模式与临时 agent 职责冲突。
3. **叠加原 agent 上下文占用**：深拷贝父完整历史，长上下文稀释 system 指令。

## 决策

采用 A（提示词约束强化）+ B（指令注入模式）+ D（机制硬约束）三层方案，明确不采用 C（上下文瘦身）。

### B 层：指令注入模式

- `InstructionModule.IsActive` 二值改为 `InjectionMode` 枚举（`None`/`Full`/`GrillSubset`），彻底删除 `IsActive`。
- `None` = 子 agent 对齐阶段不注入（等价旧 `IsActive=false`）。
- `Full` = 完整基础指令（普通 agent/子 agent 实现阶段，等价旧 `IsActive=true`）。
- `GrillSubset` = 临时父/验收者注入裁剪版基础指令：`FormatText` 全文 + `RuleText` 去 `SubmitInquiry` 冲突句后的通用段落（工具纪律/文件窗口/Workspace 安全/Shell 安全），**排除循环模型段**（其"无需工具 → 直接回复用户"与"禁止纯文本"冲突）。
- `GrillSubset` 来源为**内部常量段落**（`RuleText` 段级拆分复用），不经过可编辑 `_instructionText`——外部编辑（IExternallyEditable）仅影响 `Full` 模式。
- `InjectionMode` 不持久化，读档默认 `Full`（与旧 `IsActive` 行为一致）。

### A 层：PromptText 折中增强式

临时父/验收者 PromptText：头部"最高优先级约束"块（编号 MUST/MUST-NOT + 加粗）+ "指令优先级声明" + "每轮自检清单"，现有"约束"节上移到"核心原则"之后，既有内容（级别感知/架构审视维度/验收流程等）原样保留。

### D 层：机制硬约束

- **D1 历史消息角色标记**：`GrillAnswererModule`/`GrillReviewerModule` 实现 `IContextContributor`（priority 90 < ConversationModule 100），注入 System 声明（`tag="history-role-marker"`）到 `conversation` section 首位，标注父历史仅供参考。
- **D2 无工具调用强制重试**：`RunFlowSystem` 门控——临时 agent（存在 `GrillAnswererModule`/`GrillReviewerModule`）无工具调用的纯文本回复立即强制重试（注入提醒 + `continue`，`MaxGrillTempRetries=2`），超限 FlowIdle 交现有监控 nag 兜底。现有委托子 agent 空回复保护不动。

## 范围与边界

- 改造对象严格限定为两个临时 agent（临时父 + 验收者）；子 agent（对齐阶段 `None`/实现阶段 `Full`）与普通 agent 指令注入行为**零变化**。
- 不采用 C 层上下文瘦身（`DeepCopyStateFromParent` 深拷贝裁剪）。

## 影响

- `InstructionModule`：`IsActive` 删除，`Build()` switch 三分支，`RuleText` 拆 5 段落常量。
- 调用点：`GrillBackendSystem`×2（GrillSubset）、`SubAgentBackendSystem`×1（None）、`PhasedPlanningBackendSystem`×1（None）、`GrillFlowTools`×1（Full）。
- `RunFlowSystem`：新增 `_grillTempRetryCount`/`MaxGrillTempRetries=2`。
- `GrillAnswererModule`/`GrillReviewerModule`：实现 `IContextContributor`；`GrillBackendSystem` 注册贡献者。
- PromptText：`GrillAnswererRole`/`GrillReviewerRole` 重构。
- 测试：新增 `InstructionInjectionModeTests`（6 例）、`GrillTempAgentContextTests`（4 例）。

## 术语

指令注入模式 / GrillSubset 指令 / 历史消息角色标记 → `grill/临时agent指令遵循强化/CONTEXT.md`。

## 相关

- ADR 0030（角色管理/指令合并）：本 ADR 在其基础上将条件贡献扩展为注入模式。
- ADR 0033（编辑策略）：外部编辑仅影响 `Full` 模式基础指令。
- ADR 0036（grill 提示词重新设计）：PromptText 增强式保留其沉淀内容。
