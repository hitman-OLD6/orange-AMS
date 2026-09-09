# AgentOptions 参数类：聚合 Agent 生成参数

Agent 生成所需的核心/框架模块聚合为 `AgentOptions` 参数类。AgentOptions 是纯数据容器 + 自带合法性校验，构造函数接收模块参数并立即校验非空（fail-fast）。Agent 构造函数（internal）接收 AgentOptions 单参数，内部拆解为强类型字段引用，不持有 options 引用。AgentBuilder 提供 `Create(AgentOptions)` 工厂方法。

> **修订（ADR 0014，2026-07-01）**：原 8 参数（含 `KernelModule`）降为 7 参数。`KernelModule` 废弃，工具职责归 `ToolRegistryModule`。`AgentBuilder.Create` 从抛 `NotImplementedException` 改为参数校验 + 转发实现。当前 7 个模块：ConfigModule、RoleModule、ContextManagerModule、AgentFlowModule、AiServiceModule、ToolRegistryModule、RoleRegistryModule。

## 考虑的替代方案

- **Agent 构造函数直接接收模块参数**（ADR 0008 原方案）：被否决——参数列表冗长，校验逻辑无处安放（要么放 Agent 构造函数污染容器，要么放 AgentBuilder 但 Builder 需重复持有引用）。引入 AgentOptions 聚合参数 + 自带校验，职责更内聚。
- **AgentOptions 无参构造 + 属性初始化 + 显式 Validate()**：被否决——必填模块无法编译期强制，运行时才能发现漏填。构造函数强制最直接。
- **Agent 持有 AgentOptions 引用**：被否决——options 是构造参数，校验完即拆解为强类型字段。持有 options 引用会造成生命周期耦合（options 变更影响 Agent）。
- **校验放在 AgentBuilder 而非 AgentOptions**：被否决——参数类最了解自己的合法条件，校验内聚在数据侧；AgentBuilder 专注于生成流程编排。

## 后果

- `AgentOptions` sealed 类，7 个只读属性 + 7 参数构造函数 + 构造时非空校验
- `Agent` 构造函数 `internal Agent(AgentOptions options)`，内部拆解为 7 个强类型字段
- `AgentBuilder.Create(AgentOptions)` 参数校验 + 转发到 `new Agent(options)`
- Agent 不持有 AgentOptions 引用，构造完 options 可被 GC
- 本 ADR 修订 ADR 0008 的"构造函数接收模块参数"为"构造函数接收 AgentOptions 单参数"
- ADR 0014 进一步修订本 ADR 的 8 参数为 7 参数（移除 KernelModule）
