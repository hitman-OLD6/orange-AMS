# 框架级定义注册表与 RoleModule 工厂模式

## 状态

已接受（2026-07-03）

## 背景

原 `CONTEXT.md` 定义"注册条目模块"模式：每个注册条目（包括 Role 定义）封装为模块，注册到注册维护模块内部。工具注册表在 ADR 0014 中脱离此模式（工具是框架级函数非 agent 级数据载体），但 Role 注册表被保留为"仍遵循此模式"。

委托机制迁移 grill 中发现：Role 定义和委托定义都是**纯静态数据**（提示词文本 + 白名单 + Schema 字符串），无运行时依赖，不需要 `ModuleBase` 的 `Owner`/`ModuleTypeId`/`AttachedSystems` 基础设施。让它们继承 `ModuleBase` 是负担。与工具不同，委托机制不连接后端——委托定义本身只需纯信息即可让 agent 通过工具使用。

同时，`RoleRegistryModule` 作为 `AgentOptions` 的 9 个必填模块之一，是空壳（无任何实现），且 Agent 不应感知 Role 列表（Role 被委托定义的 `BoundRoleId` 引用，发起委托时由框架使用委托指定的 Role 构造子 Agent）。

`RoleModule` 当前提示词为 hardcoded `const string`，无 RoleId，无白名单数据，无法支持 Role 切换。

## 决策

1. **Role/委托注册表降为框架级全局静态类**：`RoleDefinitionRegistry` 和 `DelegationTypeRegistry` 是静态类（不继承 `ModuleBase`），框架初始化时填充。工具通过静态调用直接访问。不是 agent 级模块，不从 `AgentOptions` 注入。

2. **`RoleRegistryModule` 从 `AgentOptions` 移除**：Agent 必填模块从 9 降为 8（6 核心 + 2 框架：`AiServiceModule` + `ToolRegistryModule`）。Agent 不感知 Role 列表。

3. **`RoleDefinition` / `DelegationDefinition` 采用 abstract class + sealed 子类**：每个内置 Role / 委托类型是一个 sealed 子类，持有固定常量数据。`DelegationJsonSchema` / `ReportJsonSchema` 类型为 `string`（abstract 属性，子类返回常量）。

4. **`RoleDefinition.CreateRoleModule()` 工厂方法**：`RoleDefinition` 提供工厂方法生成 `RoleModule` 实例。`RoleModule` 字段与 `RoleDefinition` 一致（RoleId + Name + PromptText + AllowedDelegationTypes + AllowedToolNames），由工厂方法填充。

5. **`RoleModule` 可运行时替换**：Role 切换 = 替换整个 `RoleModule` 实例（区别于其他核心模块的构造时绑定）。这是核心模块中的特例，因为 Role 身份本身是可变的（内部委托 MRA 场景）。

6. **模块化工具结果模式**：`ToolResult` 只返回操作状态（成功/失败），实际内容通过工具创建或更新的普通模块（`IContextContributor`）注入上下文。`FileWindowModule` 是已有实例；委托发现工具（列出委托、读取 Schema）和 `SubmitReport` 也采用此模式。

## 考虑的替代方案

- **保留 RoleRegistryModule 为 agent 级框架模块**：被否决——Role 定义是纯静态数据无运行时依赖，Agent 不应感知 Role 列表。`RoleRegistryModule` 是空壳，存在 `AgentOptions` 中无实际用途。
- **RoleModule 持有 `RoleDefinition` 引用而非扁平字段**：被否决——采用扁平字段 + 工厂方法，使 Role 切换时可直接替换整个模块实例，无需更新引用或逐字段更新。
- **RoleModule 可变（`UpdateRole` 方法逐字段更新）**：被否决——替换整个模块实例更简洁，避免部分状态更新的一致性问题，且模块注销/注册路径已完善（ADR 0021）。
- **委托/Role 注册表作为 agent 级框架模块的代理引用**：被否决——增加不必要的间接层，工具可直接静态访问框架级注册表。

## 后果

- `AgentOptions` 从 9 个必填模块降为 8 个，`Agent` 构造函数、`AgentBuilder.Create`、所有调用点需更新
- `RoleRegistryModule` 文件删除，`CONTEXT.md` 中"注册条目模块"条目修订（Role/委托注册表也不遵循此模式）
- `RoleModule` 成为可替换核心模块——未来 `RoleSwitchSystem` 替换 `RoleModule` 实例而非更新字段
- `RoleModule` 需支持核心模块运行时替换机制（当前 `RegisterCoreFrameworkModule` 是 internal 构造期调用，需补充替换路径）
- `RoleModule` 从 hardcoded const 改为构造参数注入，所有现有 `Agent` 构造代码需适配
- 模块化工具结果模式作为跨阶段决策影响阶段 4-5 的工具设计
