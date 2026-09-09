# Agent 容器：字段引用与多实例字典

Agent 直接字段引用 8 个核心/框架模块（ConfigModule、RoleModule、ContextManagerModule、AgentFlowModule、KernelModule、AiServiceModule、ToolRegistryModule、RoleRegistryModule），构造函数接收这些模块作为必填参数。构造函数标记为不直接调用，由 AgentBuilder 生成（骨架阶段 AgentBuilder 占位空类）。普通模块通过 `RegisterModule` 注册。模块查询用 `Dictionary<Type, List<IModule>>` 支持多实例，单实例查询取最早注册的一个。

## 考虑的替代方案

- **Agent 不硬编码具体模块字段，只提供通用容器**：agent 只提供 `GetModule<T>()`，不持有强类型字段。被否决——文档明确"agent 持有这些模块的强类型非空引用字段"，强类型引用是 agent 身份的一部分，通用容器丢失类型信息。
- **`_modulesByType` 用 `Dictionary<Type, IModule>` 单实例**：每个类型只存一个。被否决——多实例模块（如未来多个 FileWindowModule）无法支持，改为 `Dictionary<Type, List<IModule>>` 统一支持单/多实例。
- **AgentBuilder 骨架阶段就实现流式 API**：被否决——骨架阶段校验逻辑不做，builder 实现无意义，占位空类即可。

## 后果

- Agent 构造函数 8 个必填参数（核心/框架模块），标记不直接调用
- 核心/框架模块同时加入 `_modules` 列表，`GetModule<T>()` 可查到所有模块
- `_modulesByType` 为 `Dictionary<Type, List<IModule>>`，单实例查询取列表第一个（最早注册）
- AgentBuilder 占位空类，后续填充流式 API 和校验逻辑
- 8 个核心/框架模块空壳类先创建（继承对应基类，无业务实现），后续迁移时填充
