# ADR 0036: grill 提示词重设计--文档即计划、对抗性 grill、需求转向

**日期**: 2026-07-19

**状态**: 已接受

**影响范围**: grill 模式提示词（GrillAlignerRole、GrillAnswererRole、DelegationModule.Build、KBConnectorModule.Build）、CONTEXT-grill 术语表

## 背景

grill 模式迁移到新委托后端（ADR 0035）后，实际运行暴露提示词设计缺陷：

1. **CONTEXT 与文档职责混淆**：agent 倾向编辑 CONTEXT 而非写实现/需求文档。CONTEXT 本应只记录术语+决策摘要，实际却被当作主要信息载体。需求/实现文档本应承担任务计划，却受旧"≤500字"和"详细实现计划不进TKB"限制而过于精简。
2. **grill 方法论缺失**：提示词是线性步骤指引，未体现 double-grill skill 的对抗性审视、术语挑战、逻辑矛盾检测等核心方法论。
3. **父子一致性保障不足**：文档没有"计划"定位，无法在无限嵌套委托链中保证父子 agent 对任务理解的一致性。

## 决策

### D1: 需求/实现文档作为完整任务计划（Q1-revise）

废除旧"≤500字"和"详细实现计划不进TKB"限制。需求/实现文档记录详细实现流程步骤、技术细节、验收标准，是父子 agent 对齐任务理解的主要载体。CONTEXT 只记录术语定义和决策摘要，不记录实现流程步骤或技术细节。

**权衡**：文档占用更多上下文空间 vs. 提供可靠跨阶段/跨 agent 一致性保障。选择后者--无限复杂任务下，对话历史不可靠（agent 切换 Role 后可能丢失），文档持久化是唯一可靠保障。

### D2: 单次 grill 不分子阶段（Q3-revise）

需求 grill / 实现 grill 是视角维度，非同一 grill 内的阶段划分。agent 与父的 grill = 自己的实现 grill；agent 克隆与子的 grill = 自己的实现 grill。单次 grill 的目标是委托者与执行者间对齐需求，不分子阶段。

### D3: grill 计划融合进需求文档（Q2+Q4-revise）

需求文档与 grill 计划在同一文件中并行。grill 过程中文档同时包含已决决策和未决问题，子 agent 通过提问驱动文档演进，临时父逐轮写入问题原文 + 回复 + 备选方案 + 拒绝原因。未决问题解决后文档自然演变为完整需求文档。仅临时父写文档（文档同一性），子 agent 通过提问驱动 + 读取验证。

### D4: 文档结构--流程和决策按逻辑先后顺序

需求文档按流程和决策的逻辑先后顺序排列。grill 中先过流程中的决策点，然后检查完整性。

### D5: grill 提问格式--不给选项

子 agent 每次列出 1 个主要问题 + 附带子问题，不给选项。临时父将问题原文记入需求文档，然后写自己的回复，以及考虑过的其他选项和不选它们的原因。与 double-grill skill 的"给推荐选项"模式不同。

### D6: 对抗性 grill

提示词用"只要找到问题就重复 grill"而非"重复 grill 确保对齐"。前者驱动 agent 主动寻找不一致，后者导致 agent 倾向于默认已对齐。grill 双方应对彼此的问题和答案保持批判性审视。

### D7: 需求转向

grill 过程中临时父判断原需求存在问题（逻辑缺陷、更优方案浮现等）时，可全面重写需求文档以转向新方向。转向后子 agent 需重新读取文档并对齐新方向。

## 涉及文件

- `Ams/src/Definitions/GrillAlignerRole.cs` -- PromptText 完全重写
- `Ams/src/Definitions/GrillAnswererRole.cs` -- PromptText 完全重写
- `Ams/src/Modules/DelegationModule.cs` -- Build() 汇报要求段落优化
- `Ams/src/Modules/KBConnectorModule.cs` -- Build() 注入段落描述优化
- `Ams/src/CONTEXT-grill.md` -- 术语更新（Q1-revise 至 D7）
