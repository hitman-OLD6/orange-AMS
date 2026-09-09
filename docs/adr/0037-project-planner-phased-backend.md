# ADR 0037: 项目规划者与多阶段委托后端

## 决策

在 AMS 框架中新增"项目规划者"功能：引入通用的**多阶段委托后端**基类 (`PhasedPlanningBackendDefinition`)，项目规划者作为其领域子类 (`ProjectPlannerBackendDefinition`)，实现三阶段线性推进（规划 → 执行 → 验证）。

## 文件清单

### 新增文件

**基类基础设施（框架级，领域无关）**

| 文件 | 说明 |
|------|------|
| `src/Definitions/PhasedPlanningBackendConfig.cs` | 多阶段后端配置（`PhaseRoleIds` + `DefaultDelegationTimeoutSeconds`） |
| `src/Definitions/PhasedPlanningBackendDefinition.cs` | 抽象基类，解析 config 并调用子类 `CreateModule` |
| `src/Modules/PhasedPlanningBackendModule.cs` | 后端模块基类（阶段管理、可见性 handler、TryAdvancePhase） |
| `src/Systems/PhasedPlanningBackendSystem.cs` | 后端 System（ExecuteAsync、grill 模式、超时、归档恢复） |
| `src/Modules/PlanDocumentModule.cs` | 计划文档模块（IContextContributor 优先度 250 末尾注入） |
| `src/Tools/BuiltIn/PhasedPlanningTools.cs` | `AdvancePhase` + `UpdatePlan` 工具 |

**项目规划者（编程领域垂直定制）**

| 文件 | 说明 |
|------|------|
| `src/Definitions/BuiltIn/ProjectPlanner.cs` | `ProjectPlannerBackendDefinition` + 3 个阶段 Role + `ProjectPlanningDelegation` |
| `src/Definitions/BuiltIn/ProjectPlannerForms.cs` | `ProjectPlanningForm` + `ProjectCompletionReportForm` + `ProjectCompletionReportDefinition` |
| `src/Modules/ProjectPlannerBackendModule.cs` | 项目规划者后端模块（当前使用基类默认 handler） |

**文档**

| 文件 | 说明 |
|------|------|
| `docs/项目规划者/需求.md` | R1-R8 需求条目（含验收清单） |
| `docs/项目规划者/实现.md` | 4 阶段实现计划（S0-S4，类/方法级伪代码） |
| `docs/项目规划者/需求-grill计划.md` | 需求 grill 记录（8 个问题全部完成） |
| `docs/项目规划者/实现-grill计划.md` | 实现 grill 记录（9 个问题全部完成） |

**测试**

| 文件 | 说明 |
|------|------|
| `tests/Orange.Ams.Tests/PhasedPlanningTests.cs` | 35 个测试（模块、计划文档、特性、Role 白名单、委托定义、集成） |

### 修改文件

| 文件 | 修改内容 |
|------|---------|
| `src/Context/BuildContext.cs` | `DefaultSectionOrder` 末尾添加 `"plan"` |
| `src/Tools/ToolFunctionAttribute.cs` | 新增 `OmitArgumentsInHistory` 属性 |
| `src/Tools/ToolFunction.cs` | 基类新增 `OmitArgumentsInHistory` |
| `src/Modules/RecordPostProcessModule.cs` | 新增 `ApplyArgumentOmission` 方法 |
| `src/Definitions/BackendDefinitionRegistry.cs` | 注册 `ProjectPlannerBackendDefinition` |
| `src/Definitions/ReportDefinitionRegistry.cs` | 注册 `ProjectCompletionReportDefinition` |
| `src/Definitions/BuiltIn/BuiltInRoles.cs` | AdapterRole `AllowedDelegationTypes` 新增 `"ProjectPlanning"` + 提示词更新 |
| `src/Systems/DelegationHandlerSystem.cs` | GrillDelegationModule 注册为 IToolVisibilityContributor + `BuildIdleReminder` |
| `src/Modules/KBConnectorModule.cs` | 需求文档移除 `doc_id`（自有文档不暴露 ID） |
| `src/Definitions/GrillAlignerRole.cs` | `ReadKbDocument` 工具说明更新 |
| `src/Tools/BuiltIn/KbQueryTools.cs` | `ReadKbDocument` 描述更新 |
| `tests/Orange.Ams.Tests/BuiltInDefinitionsTests.cs` | AdapterRole 测试更新（count 6→7） |
| `playground/Program.cs` | `ToolReflectionScanner.ScanType<PhasedPlanningTools>()` |
| `app/OrangeApp.cs` | 注册 3 个 Planner Role + `ProjectPlanningDelegation` |
| `src/CONTEXT-delegation.md` | `CONTEXT-grill.md` | 新增"项目规划者与多阶段后端"章节 + 术语 |

## 架构决策摘要

1. **多阶段后端通用化**：基类 `PhasedPlanningBackendDefinition`(abstract) 抽象三阶段生命周期，子类做领域定制
2. **阶段转换**：`AdvancePhase` 工具 → `PhasedPlanningBackendModule.TryAdvancePhase()` → `RoleSwitchSignal` → `RoleSwitchSystem.SwitchRole`，不可逆
3. **计划管理**：`PlanDocumentModule`（IContextContributor 末尾注入，IArchiveSerializable），`UpdatePlan` 工具参数省略（`OmitArgumentsInHistory`）
4. **共享可见性**：为 PhaseRoleIds 注册保留指定范围 OwnerRoleId 的 handler，排除 GrillAlignerRole
5. **grill 支持**：`PhasedPlanningBackendModule` 继承 `GrillCapableBackendModule`，ExecuteAsync 检测并注册 `GrillDelegationModule` + `KBConnectorModule`
6. **超时**：`DefaultDelegationTimeoutSeconds = 7200`（2 小时），`linkedCts.CancelAfter`
7. **无共享提示词**：`WorkflowPrompt = null`，每个 Role 的 PromptText 独立承载阶段工作流程
8. **工具白名单**：Phase 1/2 无 WriteFile/ReplaceInFile/ExecuteShell，仅 UpdatePlan + AdvancePhase；Phase 3 有 ExecuteShell + 写入工具
