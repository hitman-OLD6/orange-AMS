# 0014 - KernelModule 废弃与工具调用自建体系

## 状态
已接受

## 上下文

ADR 0013 决定 AMS 独立项目不依赖 SK。但骨架代码中仍保留 `KernelModule` 作为框架模块（决策 20），其原始职责是"封装 SK Kernel 实例 + 插件注册数据"。AMS 不依赖 SK 后，`KernelModule` 变为空壳。

工具调用体系 grill（决策 46-72）对齐了完整的工具调用设计：工具函数元数据表示、schema 推导、注册表、可见性、执行流程、错误处理。这些职责需要一个承载模块。

有两个选择：
1. **保留 KernelModule，重新定义为工具基础设施承载者**——保持 8 参数 AgentOptions 不变，但 KernelModule 的名字与已废弃的 SK Kernel 语义冲突
2. **废弃 KernelModule，全部工具职责归 ToolRegistryModule**——AgentOptions 从 8 参数降为 7 参数，ToolRegistryModule 承接工具类型定义 + 注册表 + 可见性 + 执行

## 决策

废弃 `KernelModule`，全部工具职责归 `ToolRegistryModule`。

1. **KernelModule 完全删除**：不再作为框架模块。所有工具职责（类型定义、注册表、可见性、执行、schema 推导）全部归 `ToolRegistryModule`。
2. **AgentOptions 从 8 参数降为 7 参数**：移除 `Kernel` 参数，保留 Config/Role/ContextManager/AgentFlow/AiService/ToolRegistry/RoleRegistry。
3. **Agent 同步移除 Kernel 字段**：构造函数从 options 拆解 7 个模块。
4. **AgentBuilder.Create 实现**：参数校验 + 转发到 `new Agent(options)`，不再抛 `NotImplementedException`。

### 工具调用自建体系组成

- **工具元数据类型**（`Orange.Ams.Tools` 命名空间）：`ToolFunction`（抽象基类）、`ToolParameter`、`ToolResult`、`ToolCallContext`（纯一次性快照）、`ToolCallHandle`（含 OwnerEntry + CancellationToken）、`ToolTags`
- **schema 推导**：`ToolSchemaBuilder` 静态类，从 .NET Type 推导 JSON Schema（简单字段 + 列表 + 字典）
- **特性标注**：`[ToolFunction(description)]` + `[ToolParameter(description)]`
- **工具函数创建**：`ToolFunctionFromDelegate`（从 CSDelegate 创建）、`ToolFunctionFromMethod`（从 MethodInfo 反射创建）
- **反射扫描**：`ToolReflectionScanner` 独立工具类，不附着模块
- **对话记录体系**（`Orange.Ams.Context.Records` 命名空间）：`ConversationRecord` 抽象基类 + `AssistantRecord`/`UserRecord`/`ToolCallRecord`/`ToolResultRecord` 子类
- **容器条目**：`ParseResultEntry`（配对字典模型，1+2N 消息）、`UserInputEntry`（UserRecord 薄层包装）
- **System**：`ToolRegistrySystem`（可见性聚合 + 工具查询出口）、`ToolExecutionSystem`（执行全流程 + 三段式错误处理）

## 理由

### 为何不保留 KernelModule 改名

- `KernelModule` 名字与 SK `Kernel` 强绑定，即使重新定义也会引起语义混淆
- 工具职责的核心是"注册表 + 执行"，`ToolRegistryModule` 名字已准确表达
- 保留空壳模块只为兼容 8 参数是过度设计，7 参数更简洁

### 为何工具职责全部归 ToolRegistryModule 而非拆分

- 工具类型定义、注册表、可见性、执行是高内聚的领域，拆分会引入跨模块耦合
- `ToolRegistryModule` 作为注册维护模块（决策 49），天然是工具的权威容器
- 执行逻辑放在附着的 `ToolExecutionSystem`（System 层），模块保持纯数据 + 基础访问器

### 为何 ToolCallContext 是纯一次性快照（无 CancellationToken）

- 未来引入跨运行时的读档存档系统时，不可变的 `ToolCallContext` 里引入 `CancellationToken` 会导致问题
- `CancellationToken` 作为执行控制层状态放在 `ToolCallHandle`，分配句柄时设定
- `ToolFunction.InvokeAsync` 签名为双参数 `(ToolCallContext, CancellationToken)`，执行时从 Handle 取出传入

## 后果

### 正面
- AMS 完全去除 SK 依赖的最后残留（KernelModule），架构边界彻底清晰
- 工具调用体系自建，拥有完整的类型控制权，不受 SK 版本升级影响
- 7 参数 AgentOptions 更简洁，减少一个必填依赖
- 工具调用流程支持三段式错误处理（前解析/执行/后执行），执行错误不崩溃

### 负面
- 无法复用 SK 的工具基础设施（schema 推导、参数绑定、反射扫描），需自建等价设施
- `ToolSchemaBuilder` 仅支持简单字段 + 列表 + 字典，不支持复杂对象递归属性（决策 51）
- `ReplyParseSystem` 和 `ConversationModule` 尚未迁移，当前 `ParseResultEntry`/`UserInputEntry` 是独立创建的，未来迁移后可能需要调整 API

### 对 ADR 0012 的影响

ADR 0012"AgentOptions 参数类"中"8 个核心/框架模块"和"8 参数构造函数"被本 ADR 修订为 7 个。`KernelModule` 参数移除，`AgentBuilder.Create` 从抛 `NotImplementedException` 改为参数校验 + 转发实现。

### 对 ADR 0013 的影响

ADR 0013"为后续自建工具调用体系奠定基础"在本 ADR 中落地实现。AMS 不依赖 SK 的约束通过工具调用自建体系得到完整验证。
