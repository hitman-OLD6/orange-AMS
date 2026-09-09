# Agent-Module-System 三层架构

采用类 ECS（Entity-Component-System）模式重构 Orange 框架：Agent 管生命周期且是模块容器，Module 管数据维护且是基础设施提供者，System（机制）管业务逻辑且附着在模块上。替代原"模块化上下文"架构中模块间通过 ContextManager.GetModule<T>() 互相访问导致的隐式耦合，将复杂度限制在机制层。

## 考虑的替代方案

- **保持模块化上下文 + 提取业务逻辑到独立 Service 类**：不改变模块容器结构，仅把 ConversationModule.CollectChatMessages 等业务逻辑提取到外部 Service。被否决——模块仍可通过 GetModule<T>() 互相访问，耦合根源未消除。
- **完全 ECS（Entity=数据组件，System=无状态处理器）**：Agent 退化为纯 ID。被否决——Agent 需要持有生命周期状态和模块引用，纯 ID 模型不适合。

## 后果

- 模块退化为纯数据+基础访问器+序列化，不含跨模块业务逻辑
- System 作为胶水代码可直接引用其他模块，突破模块访问限制
- 核心模块和框架模块是 agent 构造必填依赖，agent 持有强类型引用
- 新代码在 `Orange.Ams` 命名空间，与旧代码渐进式共存迁移
