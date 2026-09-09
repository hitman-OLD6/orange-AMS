# Role 管理器、InstructionModule 合并、内部委托数据容器与临时 Agent

## 状态

已接受（2026-07-06）

## 背景

多角色 Agent / Agent 间通讯等高级特性的基础设施需要落地。经需求 grill 与实现 grill 对齐（详见 `ROLE-SWITCH-TEMP-AGENT-需求.md` / `ROLE-SWITCH-TEMP-AGENT-GRILL-PLAN.md`），确认两项独立基础设施：

1. **RoleModule 替换机制（L2）**：支持同一 Agent 运行时切换 Role（MRA 场景），含 `RoleSwitchSystem` 编排 + `InternalDelegationModule`/`InternalReportModule` 数据容器。不含 MRA 完整流程。
2. **临时 Agent（L1）**：短命 Agent 的生命周期定义。纯生命周期，不含 AnswererRole/询问-解答协议。

ADR 0022 决策 5 将 `RoleModule` 定义为"可运行时替换——替换整个实例"，ADR 0023 决策 7 将 `DelegationProtocolModule` 定义为独立普通模块。本次修订两者。

## 决策

1. **RoleModule 从"可替换实例"改为"role 管理器"（修订 ADR 0022 决策 5）**：
   `RoleModule` 实例稳定，Role 切换时更换内部数据（非替换实例）。新增 `ApplyRole(RoleDefinition)` 方法更新全部字段 + `RoleDefinition` 引用，不触发 `ConfigSystem.Remerge`（re-merge 归 `RoleSwitchSystem` 编排）。覆写 `CreateSystems` 创建 `RoleSwitchSystem`。

2. **DelegationProtocolModule 合并到 InstructionModule（修订 ADR 0023 决策 7）**：
   `DelegationProtocolModule` 删除。`InstructionModule` 从"角色无关"改为"条件贡献"：基础指令（始终注入，AuthorRole.System）+ 委托协议（Role 有委托能力时注入，AuthorRole.User + tag "delegation-protocol"）+ 解答提示词（Role 为解答 role 时注入，扩展点，当前空占位）。提示词五层架构合并为四层。

3. **RoleSwitchSystem 独立 System 附着 RoleModule**：
   `RoleSwitchSystem` 附着于 `RoleModule`，编排 Role 切换：查找 `RoleDefinition` → `ApplyRole` 换数据 → `ConfigSystem.Remerge`。由 `RunFlowSystem` 的 `RoleSwitchSignal` 分支调用，异常由 `RunFlowSystem` try-catch 处理。`AgentFlowModule.CreateSystems` 从 `RoleModule.RoleSwitchSystem` 拉取并传入 `RunFlowSystem` 构造。

4. **InternalDelegationModule / InternalReportModule 数据容器（L2）**：
   `InternalDelegationModule`（7 字段：`InternalDelegationId`/`OriginRoleId`/`TargetRoleId`/`DelegationJson`/`ReportSchema`/`Status`/`WorkflowPrompt`）：条件贡献 goal section + `SubmitInternalReport` 工具可见性（`TargetRoleId` 匹配 + `Active` 时）。`InternalReportModule`（4 字段：`InternalDelegationId`/`OriginRoleId`/`ReportJson`/`ReportStatus`）：条件贡献 delegation section（`OriginRoleId` 匹配 + `ReportJson` 非空时）。均实现 `IArchiveSerializable`，注册到 `ArchiveSystem.OrdinaryModuleTypes`。`ReportStatus` 复用已有枚举。

5. **临时 Agent = 普通 Agent + 设计保证不归档（L1）**：
   临时 Agent 是普通 `Agent` 实例，无代码级区分（无标志位、无结构缺失）。框架逻辑保证不调 `Archive()`。`AgentRegistry` 正常注册，`Destroy` 正常工作。崩溃即丢失。服务于询问-解答协议等短命场景。

6. **提示词五层 → 四层**：
   原：InstructionModule / RoleModule / DelegationProtocolModule / DelegationModule / InternalDelegationModule。
   新：InstructionModule（含委托协议条件贡献）/ RoleModule / DelegationModule / InternalDelegationModule。

## 考虑的替代方案

- **RoleModule 替换实例（ADR 0022 原方案）**：否决——替换核心模块实例涉及模块注销/注册、贡献者重注册、强类型引用更新等复杂路径。role 管理器模式（实例稳定 + 换数据）更简洁，避免部分状态更新的一致性问题。
- **DelegationProtocolModule 保留为独立模块**：否决——InstructionModule 常驻且已有条件贡献能力，合并后减少模块数量、简化注册路径（无需 Agent 构造时条件注册），且委托协议与基础指令同属 instruction section 语义内聚。
- **临时 Agent 加标志位区分**：否决——设计保证足够，加标志位增加不必要的复杂性。临时 Agent 与普通 Agent 行为完全一致，仅生命周期约定不同。

## 后果

- 修订 ADR 0022 决策 5（RoleModule 可替换实例 → role 管理器）
- 修订 ADR 0023 决策 7（DelegationProtocolModule 独立模块 → 合并到 InstructionModule）
- `RoleModule` 新增 `RoleSwitchSystem` 属性 + `CreateSystems` 覆写 + `ApplyRole` 方法
- `InstructionModule` 新增 `DelegationProtocolText`/`AnswererInstructionText` 常量 + `Build` 改为三步条件贡献
- `DelegationProtocolModule.cs` 删除，`Agent.cs` 删除条件注册块，`ArchiveSystem.OrdinaryModuleTypes` 删除条目
- `RunFlowSystem` 主构造函数新增 `RoleSwitchSystem` 参数，`RoleSwitchSignal` 分支实现
- `AgentFlowModule.CreateSystems` 拉取 `RoleSwitchSystem` 传入 `RunFlowSystem`
- 新增 `InternalDelegationModule.cs` / `InternalReportModule.cs`，注册到 `ArchiveSystem.OrdinaryModuleTypes`
- `CONTEXT.md` / `Systems/CONTEXT.md` / `future-guidance.md` 术语更新
