# 0013 - AMS 独立项目，不依赖 SK 与 OrangeAgent

## 状态
已接受

## 上下文

Orange 框架基于 Semantic Kernel（SK）开发，当前 `OrangeAgent`（旧代码）深度依赖 SK 的 `IChatCompletionService`、`Kernel`/`KernelFunction`/`KernelPlugin`、`ChatMessageContent`/`FunctionCallContent`/`FunctionChoiceBehavior` 等类型。

AMS（Agent-Module-System）重构架构正在搭建骨架。骨架代码此前通过 `Orange.csproj` 的 `<Compile Include>` 编译进旧项目，与旧代码共享同一程序集，间接继承 SK 依赖。

经分析，SK 在 Orange 中的实际价值已退化为：
- LLM 连接器（`IChatCompletionService`）——AMS 已设计 `IAiServiceClient` 替代，且 `DeepSeekChatService` 本就是自建实现
- 工具包装/参数绑定/schema 推导——自建成本约 255 行代码
- 协议数据模型（`ChatMessageContent`/`AuthorRole`/`FunctionCallContent`）——AMS 有自建 `Message`/`Fragment`/`ContainerEntry`

SK 的高级功能（Skill 反射扫描、MCP 集成、OpenAPI 插件、Memory/VectorStore、Agent 体系、Planner）均无法原生作用到 Orange 的模块化上下文和模块化 agent，需要桥接层才能接入 `ToolRegistry`，而桥接层本身不需要 SK。

SK 引入的代价：
- 整个 `semantic-kernel/` 子目录（205 文件）作为项目引用
- `SemanticKernel.Abstractions` + `SemanticKernel.Core` 两个项目的编译依赖
- 36 个旧代码文件 `using Microsoft.SemanticKernel` 的耦合
- AMS 重构后仍需维护 `KernelModule` 这个仅为兼容旧代码的框架模块

## 决策

1. **AMS 作为独立项目**：`Orange.Ams.csproj` 独立于 `Orange.csproj`，不引用 SK，不引用 OrangeAgent。
2. **AMS 不依赖 SK**：AMS 代码中不出现任何 `using Microsoft.SemanticKernel.*`。需要 SK 类型替代品的，自建轻量实现。
3. **旧代码保留 SK 引用**：`OrangeAgent`（旧代码）当前稳定运行，保留 SK 依赖不动，直到 AMS 迁移完成后再整体替换。
4. **AMS 不依赖 OrangeAgent**：AMS 是新架构骨架，不引用旧代码。迁移期间旧代码可引用 AMS（单向依赖），AMS 不反向引用旧代码。

### 已执行的项目结构调整

- 新建 `Ams/Orange.Ams.csproj`，TargetFramework=net8.0，RootNamespace=Orange.Ams，无任何 ProjectReference。
- 从 `src/Orange/Orange.csproj` 移除 `<Compile Include="..\..\Ams\src\**\*.cs">` 项，AMS 源文件不再编译进旧项目。
- `Orange.Ams.csproj` 加入 `Orange.sln` 解决方案。

### 已执行的 SK 依赖移除

AMS 骨架代码中仅 2 个文件引用了 SK，均只使用 `AuthorRole`：
- `Context/Message.cs`——`AuthorRole` 作为消息作者角色字段类型
- `Context/ContextOperationContainer.cs`——`InjectFragment` 快捷方法接收 `AuthorRole` 参数

自建 `Context/AuthorRole.cs` 替代：
- sealed 类，持有 `Label` 字符串
- 静态预定义实例：`System`/`User`/`Assistant`/`Tool`
- 大小写不敏感相等性比较
- API 表面与 SK `AuthorRole` 对齐，便于未来旧代码迁移时平滑替换

## 理由

### 为何不让 AMS 继续共享 Orange.csproj

ADR 0005 的"渐进式共存迁移"策略假设新旧代码在同一项目内共存。但实践表明：
- 同一项目意味着 AMS 间接继承 SK 依赖，无法验证"AMS 不需要 SK"的假设
- 旧代码的 `using Microsoft.SemanticKernel` 会通过编译器隐式传播到 AMS 文件
- 独立项目强制隔离，编译期即可保证 AMS 不引入 SK 依赖

### 为何不立即移除旧代码的 SK 依赖

- 旧代码（`OrangeAgent`、`AiService`、`AgentExecutor` 等 36 个文件）稳定运行，移除 SK 需要自建工具调用体系（~255 行）+ 修改 26 个文件
- AMS 骨架阶段尚未实现工具调用、AI 服务等基础设施，无法支撑旧代码运行
- 迁移策略：AMS 逐步实现基础设施 → 旧代码逐模块迁移到 AMS → 旧代码全部迁移完成后移除 SK

### 为何 AMS 不引用 OrangeAgent

- AMS 是新架构，设计原则是模块化、System 胶水、贡献者模式，与旧代码的 `ContextManager`/`OrangeAgent` 架构根本不同
- 若 AMS 引用旧代码，会引入旧代码的 SK 依赖（传递依赖），破坏"AMS 不依赖 SK"的约束
- 迁移期间允许旧代码引用 AMS（单向），AMS 保持纯净

## 后果

### 正面
- AMS 编译期保证不依赖 SK，架构边界清晰
- AMS 可独立编译、独立测试，不受旧代码变更影响
- 自建 `AuthorRole` 等轻量替代品，AMS 拥有完整的类型控制权
- 为后续自建工具调用体系（`ToolFunction`/`ToolCallContent`/`ToolResultContent` 等）奠定基础

### 负面
- AMS 无法复用旧代码的工具实现、AI 服务实现，需自建等价设施
- 迁移期间存在两套并行代码（旧 OrangeAgent + 新 AMS），维护成本增加
- `AuthorRole` 等自建类型与 SK 类型并存，旧代码迁移到 AMS 时需要类型替换

### 对 ADR 0005 的影响

ADR 0005"渐进式共存迁移"中"新旧命名空间在同一项目（`Orange.csproj`）内共存"的策略被本 ADR 修订：AMS 拆分为独立项目，不再编译进 `Orange.csproj`。共存方式从"同项目内命名空间共存"变为"独立项目间单向引用"。
