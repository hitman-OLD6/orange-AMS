# ADR 0038: 任务颗粒度级别--3 级职责划分标准

**日期**: 2026-07-20

**状态**: 已接受

**影响范围**: ProjectPlanner 提示词（PlannerPlanningRole、PlannerExecutionRole）、grill 提示词（GrillAlignerRole、GrillAnswererRole）、CodeImplementationForm 表单、CONTEXT-delegation.md、CONTEXT-grill.md

## 背景

ProjectPlanner 的 grill 机制存在效率问题：agent 在小问题之间反复询问，没有建立起高效的职责划分体系。根因：

1. **PlannerPlanningRole 颗粒度标准模糊**：提示词仅说"选择任务颗粒度（文件/类/方法级）"和"约 500-1000 行/组"，无判定标准。
2. **grill 无级别感知**：GrillAlignerRole 提示词要求"识别决策点"但不界定哪些决策点属于本委托职责范围。结果在抽象任务上问过细问题，在细节委托上做全局决策。
3. **委托内容无级别信息**：CodeImplementationForm 无字段告诉被委托方决策权限边界。

## 决策

### D1: 3 级颗粒度定义

定义三级任务颗粒度，每级有明确的决策边界：

| 级别 | 本委托决策 | 上级已决策 | 下级自主 |
|------|----------|----------|---------|
| 文件级（file） | 文件职责、依赖、公共API | 整体架构 | 类结构、方法设计 |
| 类/功能流程级（class） | 类职责、方法签名、数据流 | 文件归属、公共API | 方法体、变量命名 |
| 方法级（method） | IO契约、边界条件、错误处理 | 类结构、方法签名 | 仅代码编写 |

### D2: 主层 = 最高未决策层级

主层判定不基于代码行数，基于"委托中最高未决策层级"：
- 文件不存在/职责未定 -> 文件级
- 文件职责已定/类结构未定 -> 类/功能流程级
- 类结构已定/方法细节未定 -> 方法级

### D3: 垂直切片--一个委托贯穿多层级

一个委托（垂直切片）可贯穿从主层到方法实现的完整链。一个 agent 执行一个垂直切片。主层决定 grill 起始深度，切片覆盖主层以下所有实现工作。与"水平切片"（按层切分）相对。

### D4: Phase 1 标注级别，Phase 2 严格遵循

Phase 1（PlannerPlanningRole）在计划文档中为每个任务标注主层级别。Phase 2（PlannerExecutionRole）严格遵循标注发起委托，软验收后可调整后续任务级别（动态计划）。

### D5: 主层+允许触及

grill 提问从主层开始，主层决策完成后级别下降到下一层。不追问上级已决策，不代决下级自主。允许触及：当下层决策影响当前层时可跨层提问，但标注原因。

### D6: 级别下降由 aligner 自行判定

GrillAlignerRole 自行判定当前层决策完成即下降到下一层，不需临时父确认。预算分配：主层优先，下降后递减，为下层留至少 3-5 轮。

### D7: 级别不匹配--标注不中断

grill 中发现主层判定有误时，aligner 在提问中标注"级别不足建议升级"，不中断 grill，继续在当前能决策的范围内对齐。SwitchToImplementation 后由实现者自行判断是否 escalate。

### D8: 向后兼容--级别字段可选

CodeImplementationForm 新增可选字段 `GranularityLevel`（string?，值域 "file"/"class"/"method"）。缺省时 grill 回退当前行为（无级别约束）。现有委托流程不受影响。

### D9: 实验范围

级别系统仅应用于 ProjectPlanner 流程中 CodeImplementation 委托的 grill（Phase 2 -> CodeImplementation agent）。不应用于 ProjectPlanning 委托自身的 grill（AdapterRole -> ProjectPlanner，项目级需求理解不适用）。验证有效后提取为全局标准复用。

## 权衡

- **主层+允许触及 vs 严格单层**：选择前者--决策层级间非完全正交（公共API方法签名既是文件级也是类级），灵活触及更实用。
- **Phase 1 标注 vs Phase 2 自行判断**：选择前者--Phase 1 有全局视角，应决定级别；Phase 2 可动态调整。
- **aligner 自判下降 vs answerer 标注建议下降**：选择前者--aligner 是对齐驱动者，应掌控节奏。
- **标注不中断 vs 中断升级**：选择前者--grill 预算有限，不应在级别错误上浪费轮次。

## 涉及文件

- `src/Definitions/BuiltIn/BuiltInDelegations.cs` -- CodeImplementationForm 新增 GranularityLevel 字段
- `src/Definitions/BuiltIn/ProjectPlanner.cs` -- PlannerPlanningRole 提示词重写（3级定义+主层判定+计划文档格式）；PlannerExecutionRole 提示词更新（委托级别+已决策摘要）
- `src/Definitions/GrillAlignerRole.cs` -- 新增级别感知 section + 修改对齐流程 step 2/3/7 + Grill 预算
- `src/Definitions/GrillAnswererRole.cs` -- 新增级别感知 section + step 3 引用
- `src/CONTEXT-delegation.md` -- 新增术语：任务颗粒度级别、主层、垂直切片、功能流程
- `src/CONTEXT-grill.md` -- 新增术语：级别下降
- `docs/任务颗粒度级别/需求.md` -- 需求文档（R1-R9）
- `docs/任务颗粒度级别/实现.md` -- 实现文档（S1-S6）

## 与 ADR 0036 的关系

ADR 0036 重设计了 grill 提示词（文档即计划、对抗性 grill、需求转向）。本 ADR 在 ADR 0036 基础上增量添加级别感知，不推翻 ADR 0036 的任何决策。级别感知 section 以"委托内容含 GranularityLevel 时生效"条件触发，缺省时完全回退 ADR 0036 行为。

## 修订记录

### 2026-07-20: grill 从"文档即计划"转向"需求阐明"

**变更**：grill 的定位从"对齐任务理解、产出任务计划"调整为"对委托本身的需求阐明"。需求文档不再记录实现流程步骤和技术细节，只记录需求阐明（功能职责、约束、验收标准、已解决的歧义）。技术实现细节和计划由实现者在实现阶段自行制定。

**影响**：
- GrillAlignerRole：核心原则从"需求文档 = 任务计划"改为"需求文档 = 需求阐明"；对齐流程从"决策点"改为"需求点"；级别感知边界规则从"不代决下级自主"改为"不涉及技术实现细节和计划"；约束新增"grill 只做需求阐明"
- GrillAnswererRole：核心原则从"文档即计划"改为"文档即需求"；级别感知从"文件决策/类决策/方法决策"改为"文件需求/类需求/方法需求"；文档组织从"按流程和决策的逻辑先后顺序"改为"按需求的逻辑结构"
- PlannerPlanningRole：3 级定义表列标题从"本委托决策什么/上级已决策/下级自主决定"改为"本委托阐明什么需求/上级已明确/实现者自行决定"；主层判定从"未决策"改为"未阐明"
- CONTEXT-grill.md：任务一致性、需求文档、实现文档、对抗性 grill 术语定义同步更新

**与 ADR 0036 D1 的关系**：ADR 0036 D1"需求/实现文档作为完整任务计划"被修订为"需求/实现文档作为需求阐明记录"。技术实现细节和计划不再进文档。
