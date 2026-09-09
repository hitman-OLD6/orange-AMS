# 工具体系术语表

AMS 架构中工具调用自建体系的术语定义。涵盖工具注册表、可见性贡献、ToolFunction/schema、ToolCallHandle/ToolResult/ToolCallContext、执行流程、阻塞/异步执行机制、工具超时、特性标注反射等。工具调用作为独立 Domain，统一放子命名空间 `Orange.Ams.Tools`。

## 工具注册表

**工具分类（注册维度）**：
工具按注册来源分为三类：
1. **框架级全局静态工具**：框架必选提供的工具（ADR 0041 拆包后的细粒度工具包：`file-window`/`file-read`/`file-op`/`file-find`/`workspace`/`shell`/`delegation`/`grill` 等，原 `basis`/`ams` 大包已拆分），由 [框架全局注册表](#框架全局注册表frameworktoolregistry) 统一持有 `ToolFunction` 实例，Agent 构造时经 `LoadFrameworkTools()` 全量拉取到 `ToolRegistryModule`（不做白名单过滤）。`ToolFunction` 实例无状态，跨 Agent 共享。调用合法性由 [工具可见性](#工具可见性贡献机制) 机制检查。
2. **Agent 级动态工具**：运行时按需注册到特定 Agent 的工具（主要是 `McpToolAdapter`），存储在 `McpConnectionModule`，不注册到 `ToolRegistryModule`。由 `McpLoader` 控制注册/注销。
3. **包装工具**：方法体内部调用 1/2 类工具的工具，存储在 `DynamicToolModule`。由 MCP 相关逻辑控制注册。具体范围待定（先留骨架）。

**框架全局注册表（FrameworkToolRegistry）**：
框架级全局静态注册表（静态类），持有所有框架级全局静态工具的 `ToolFunction` 实例。框架启动时（`OrangeApp.Initialize`）由 `ToolReflectionScanner` 扫描静态工具类并注册。Agent 构造时经 `ToolRegistryModule.LoadFrameworkTools()` 从此注册表全量拉取。与 `RoleDefinitionRegistry`/`DelegationTypeRegistry` 同属框架级全局静态注册表模式。

**工具提供者（IToolProvider）**：
工具存储模块的统一接口（`GetTool(string name) -> ToolFunction?` + `GetAllTools() -> IReadOnlyList<ToolFunction>`）。三个实现：`ToolRegistryModule`（框架级全局静态工具）、`McpConnectionModule`（MCP 工具）、`DynamicToolModule`（包装工具+其他动态工具）。`ToolRegistryModule` 维护 `List<IToolProvider>` provider 列表（含自身），可见性聚合和执行查找遍历所有 provider 按工具名匹配。Provider 在自身模块注入逻辑中注册到 `ToolRegistryModule`（`RegisterProvider`/`UnregisterProvider`），与可见性贡献者注册（`RegisterVisibilityContributor`/`UnregisterVisibilityContributor`）分开。

**工具注册表实现**：
`ToolRegistryModule` 作为框架模块，同时承担：(1) 框架级全局静态工具存储（`Dictionary<string, ToolFunction> _tools`）；(2) provider 列表管理（`List<IToolProvider> _providers`，构造时含自身）；(3) 可见性贡献者注册表；(4) layer/Handle 管理。实现 `IToolProvider` 接口（`GetTool`/`GetAllTools` 只返回自身 type 1 工具）。跨 provider 聚合查询经 `GetToolFromAnyProvider`/`GetAllToolsFromAllProviders`（internal）。

**ToolRegistryModule 内部数据结构**：
- 工具注册表：`Dictionary<string, ToolFunction> _tools`（框架级全局静态工具，经 `LoadFrameworkTools` 全量拉取）
- provider 列表：`List<IToolProvider> _providers`（含自身为第一个，`RegisterProvider`/`UnregisterProvider` 管理）
- 可见性贡献者注册表：`List<IToolVisibilityContributor> _visibilityContributors`（agent 级可见性贡献者列表，与 provider 列表独立维护）
- layer/Handle 管理：`Dictionary<string, LayerState> _layers`（layer 名->`LayerState`，`LayerState` 封装 `List<ToolCallHandle> Handles` + `int TotalCount` + `int CompletedCount` + `bool IsAsync`，ADR 0026）
- 公开 API：`Register/Get/GetAll`（自身注册表）、`LoadFrameworkTools`（全局拉取）、`RegisterProvider/UnregisterProvider/GetProviders`（provider 管理）、`GetToolFromAnyProvider/GetAllToolsFromAllProviders`（多源聚合，internal）、`RegisterVisibilityContributor`（可见性）、`AllocateLayer/RegisterToolCall/GetLayerHandles/IsLayerComplete`（layer/Handle）、`GetLayerState`（internal）
- **`TrySignalLayer`/`HasIfWaitTrue`/`SignalPosted` 已删除**（ADR 0024）
- **无 RemoveLayer**--layer 不手动移除，随 agent 实例销毁
- 数据维护方法在模块内，业务逻辑在附着的 System 中

**ToolRegistryModule 附着的 System 清单**（两个 System 职责正交）：
- **ToolRegistrySystem**：可见性聚合（遍历贡献者取并集）+ 工具查询出口。`GetRawVisibleTools` 遍历所有 provider 聚合工具集（`GetAllToolsFromAllProviders`），再走白名单/黑名单过滤。触发时机：`ContextBuildSystem` 构建管线最后一步通过 `ContextAdapter` 拉取可见工具集时。
- **ToolExecutionSystem**：工具执行全流程 + 三段式错误处理 + 统一错误捕获 + layer 完成信号投递。工具查找经 `GetToolFromAnyProvider`（跨所有 provider 匹配）。触发时机：`ReplyParseSystem` 解析出 tool_call、创建 Handle 并注册后触发。阻塞 layer 完成时投递 `LayerCompleteSignal`，唤醒判定由 `RunFlowSystem` 检查 `FlowState` 决定（ADR 0026）。
- **ToolReflectionScanner**：反射扫描带 `[ToolFunction]` 的方法->构造 `ToolFunctionFromMethod`->注册。**独立工具类（非 System，不继承 `SystemBase`）**，不附着任何模块。构造函数接收 `Action<ToolFunction>` 回调，可注册到 `FrameworkToolRegistry.Register`（框架启动）或 `ToolRegistryModule.Register`（测试手动扫描）。

## 工具可见性贡献机制

**工具可见性贡献者**：
模仿上下文贡献者模式。模块继承工具可见性贡献者接口 = 具备能力；特性标记 = 声明参与；注册到 ToolRegistryModule = 实际生效。API 请求构建时聚合所有贡献者的可见工具集。

**ToolRegistryModule 作为 provider 管理者与可见性出口**：
ToolRegistryModule 是工具可见性贡献者的唯一注册表，也是 provider 列表的管理者。对外（如 ContextBuildSystem 构建请求时）通过 `GetAllToolsFromAllProviders` 聚合所有 provider 的工具，再经可见性过滤后返回可见工具集。`Get(name)` 为 `internal` 只返回自身 type 1 工具；`GetToolFromAnyProvider(name)` 为 `internal` 跨所有 provider 查找，供 `ToolExecutionSystem` 获取原始工具执行。Provider 列表与可见性贡献者列表独立维护（职责不同：provider = 存储查询，visibility = 可见性白名单）。

**工具可见性分层与注入机制**：
采用"框架全局注册表全量拉取 + agent 级可见性控制"分层设计：
- **框架全局注册表全量拉取**：框架启动时将静态工具扫描注册到 `FrameworkToolRegistry`（全局静态）。Agent 构造时经 `LoadFrameworkTools()` 全量拉取到自身 `ToolRegistryModule`（不做白名单过滤）。子 Agent 与主 Agent 走同一路径，不经父 Agent 注册池中转。
- **agent 级可见性控制**：`IToolVisibilityContributor`（白名单 + 黑名单模式）由 agent 内模块实现，贡献 agent 级可见性约束。白名单贡献可见工具，黑名单排除工具，最终可见集 = 白名单并集 - 黑名单并集。
- **API 请求构建流程**：构建 API 请求时，`ToolRegistrySystem` 遍历所有已注册的 `IToolVisibilityContributor`，聚合可见工具名集合（白名单并集 - 黑名单并集），从所有 provider 聚合的工具集中匹配对应的 `ToolFunction` 集合，交给 `ContextAdapter` 序列化注入到 API 请求。

**工具可见性聚合策略**：
白名单并集 - 黑名单并集模式--基线默认全不可见，可见集 = 所有 `IToolVisibilityContributor` 白名单的并集，减去所有贡献者黑名单的并集。空集贡献 = 不贡献（弃权），非空集 = 叠加。黑名单空集 = 不排除任何工具（弃权）；黑名单非空 = 从白名单并集中删除黑名单中出现的工具名。黑名单为全局跨贡献者排除--任一贡献者的黑名单可排除其他贡献者白名单贡献的工具；同名工具黑名单优先级高于白名单（黑名单胜出）。ADR 0041 收紧动态许可后，可见性贡献者收窄为四类：`RoleModule`（[Role 三白名单并集](#role-三白名单并集role-whitelist-union) 作基线白名单）、`McpConnectionModule`/`DynamicToolModule`（MCP/动态包，provider 变更驱动）、`ReportExtractionModule`（[工具没收](#工具没收tool-confiscation) 黑名单）。原状态门控贡献者（FileWindow/FileHistory/委托/阶段/grill/skill/模态等）全部静态化移除。无贡献者 -> 空集（无可见工具）。

**动态工具静态化（Dynamic Tool Staticization）**：
ADR 0041（2026-08-09）架构决策——将不必要的动态 tool 注入更换为"不变的 tool 表"。`ToolRegistrySystem.GetVisibleTools()` 首次构建后缓存，之后每轮直接返回缓存；仅低频失效事件重建：Role 切换、MCP/provider 注册/注销、动态包加载、工具没收激活/解除、工具注册/注销。状态门控贡献者导致的 tools 数组每轮变化（缓存命中率降至约 75%）被消除。
_Avoid_: 动态工具注入（激进方案，注意力收益有限、缓存率低）

**工具包拆分（Tool Package Splitting）**：
ADR 0041 物理拆包——原 `basis`/`ams` 大包按功能拆为细粒度工具包（`file-window`/`file-read`/`file-find`/`file-op`/`workspace`/`shell`/`lint`/`modality`/`attachment`/`workspace-doc`/`doc-write`/`web`/`uitest`/`compression`/`file-history`/`grill`/`context`/`skill`/`phased-planning`/`mcp`/`package`/`reflection`/`dev-guide`）。工具全名 = `{新包名}_{toolId}`，全名变更无旧名兼容映射（破坏性更新）。机制必需工具（`delegation`/`internal-delegation`）由引擎无条件注册，不随版本声明（不在 EngineToolCatalog/manifest）。

**阅读工具二次拆包（2026-08-28）**：
原 `file-read` 包（文件窗口三工具）二次拆分：窗口三工具（`OpenFileWindow`/`AdjustFileWindow`/`CloseFileWindow`）迁入新包 `file-window`；`file-read` 重新定义为 [直接阅读工具](#直接阅读工具direct-read-tool)。role 同时声明 `file-window` + `file-read` 两个包，由 [文件窗口启用开关](#文件窗口启用开关enablefilewindow) 二选一启用、排除另一个。破坏性改名，无旧名兼容映射，JSON 由 C# 自动生成，不考虑任何旧归档。

**直接阅读工具（Direct Read Tool）**：
`file-read` 包的传统文件阅读工具（`ReadFile`）——以 tool 返回值形式返回文件内容（`{ path, startLine, endLine, totalLines, content }`，content 无行号标记），不创建 [FileWindowModule](#filewindowmodule文件阅读窗口模块)、不注入上下文、不追踪文件变更。与 FileWindowModule 的窗口注入机制互为替代，由 [文件窗口启用开关](#文件窗口启用开关enablefilewindow) 二选一。
_Avoid_: 直接读（口语化）、传统读（泛义）

**文件窗口启用开关（enableFileWindow）**：
`ConfigModule` 上的 bool 配置（默认 false），控制"窗口化 vs 直接阅读"二选一：true 启用 `file-window` 包（窗口）、排除 `file-read` 包；false 反之。agent 新建时冻结到 `ToolRegistryModule.FileWindowEnabled`，agent 生命周期内不变（记入归档），不随配置 reload 变化——保证 tools 数组稳定（缓存命中率）。
_Avoid_: 窗口开关（口语化）

**Role 三白名单并集（Role Whitelist Union）**：
`RoleDefinition` 的可见工具声明三路并集：`AllowedToolNames`（单工具全名）∪ `AllowedPackages` 展开（声明的工具包内全部工具）∪ `AllowedTags` 展开（标签→包→工具）。展开结果缓存于 `RoleModule`（ApplyRole 时失效），工具表缓存失效由 `RoleSwitchSystem` 切换时联动。静态化门控工具拆入对应包后由 Role 声明包获得常驻可见性，不适用状态调用靠工具内部校验返回错误。

**per-Agent 工具表缓存（Per-Agent Tool Table Cache）**：
ADR 0041 工具表缓存——`ToolRegistrySystem` 持有 `_visibleToolsCache`（可见工具列表），首次请求构建，`InvalidateVisibleToolsCache()` 由 `ToolRegistryModule`（工具注册/注销、provider 注册/注销、可见性贡献者注册/注销时自动调用）与外部（`RoleModule.ApplyRole` Role 切换、`ReportExtractionModule.Activate` 工具没收）触发重建。保证 tools 数组在 agent 生命周期内稳定，provider 侧 conversation 前缀缓存不被工具状态变化击穿。

**工具没收（Tool Confiscation）**：
委托超时宽限期（ReportExtractionModule）激活时，黑名单没收全部工具仅留 `delegation_SubmitReport`，强制被委托 agent 立即汇报。ADR 0041 下作为合法低频失效事件触发工具表缓存重建（否则黑名单不生效）。术语详述见 `CONTEXT-delegation.md`。

**工具分区（Tool Partition）**：
工具可见性域的分组概念--工具按分区组织，Role 通过声明使用的分区获得该分区下全部工具的可见性。与已废弃的上下文"分区（partition）"无关，与上下文构建域的"section"分属不同域（工具可见性域 vs 上下文构建域）。工具分区是工具的可见性分组单位，不是上下文分段。
_Avoid_: 上下文分区（已废弃概念）、section（上下文构建域概念）

**多源工具聚合查询**：
发送 API 请求时，`ToolRegistrySystem` 接收可见性白名单（来自贡献者的白名单并集-黑名单并集），然后遍历所有已注册 `IToolProvider`，按工具名匹配白名单中的工具，构建完整 `tools` 数组。执行和合法性判断时同样走 `GetToolFromAnyProvider` 按工具名匹配，不再只查 `ToolRegistryModule` 内部字典。同名工具按 provider 列表顺序首个匹配（`ToolRegistryModule` 自身优先）。

**原始工具直接可见（简化模型）**：
注册时存储**原始工具**，`ToolRegistryModule.Get(name)` 为 `internal`（只返回自身 type 1 工具）。`GetToolFromAnyProvider(name)` 为 `internal`（跨所有 provider 查找，供 `ToolExecutionSystem` 执行）。`ToolRegistrySystem.GetVisibleTools()` 从所有 provider 聚合后返回原始工具（不再注入 layer 协议参数）。同一次回复的所有 tool_call 共享同一个 auto layer，全部完成后再启动流程。`async_exec` 工具已封存（`#if false`），`if_wait` 已废弃（ADR 0024）。

## 工具函数元数据

**ToolFunction（工具函数抽象基类）**：
含 `Name`/`Description`/`Parameters`（`IReadOnlyList<ToolParameter>`）/`ReturnType` 元数据 + 抽象 `InvokeAsync` 方法 + `FunctionSchema`（`JsonElement`，构造时由 `ToolSchemaBuilder.BuildFunctionSchema(this)` 自动生成并缓存）+ 抽象 `WithParameters(ToolParameter[])` 方法（创建附加参数的副本）。两种子类创建方式：`ToolFunctionFromDelegate`（从 CSDelegate + 手动参数元数据创建）、`ToolFunctionFromMethod`（从 MethodInfo 反射创建）。`InvokeAsync` 签名为 `InvokeAsync(ToolCallContext context, CancellationToken cancellationToken) -> Task<ToolResult>`。

**ToolParameter（工具参数）**：
sealed 数据类，字段 `Name`/`Description`/`Type`/`IsRequired`/`JsonSchema`。`IsRequired` 不由特性提供，从 C# 参数签名推导：无默认值 = `true`，有默认值 = `false`。

**工具调用内容模型**：
工具调用记录和结果**不**作为独立 `ContainerEntry`，而是作为独立 `Message` 放在同一个 `ContainerEntry` 里（与助手消息一起，1+2N 配对）。对话历史模块内部用 `ConversationRecord` 子类分类（`ToolCallRecord`/`ToolResultRecord`），容器内用 sealed `Message` + 标签区分。详见 `Context/CONTEXT.md`。

**历史参数截断（History Argument Truncation）**（已废弃，2026-08-13）：
~~`ToolFunction` 的可选行为（特性 `TruncateArgumentsInHistory`，`int`，默认 0=不截断）：上下文构建时，已标注工具的历史 `ToolCallRecord` 副本对 `ArgumentsJson` 递归处理每个字符串值--字符长度 >= 2L 时保留首尾各 L 字符、中间以 `[...省略 N 字...]` 替代（N=原长度-2L，L 为特性值），长度 < 2L 不动；重组为合法 JSON。原始记录保留全文供读档恢复。~~已由 [滚动保留结果](#滚动保留结果history-retention) 替代。替代原因：agent 绝对相信截断后的 tool 调用记录，把残缺参数当真实参数范例，对上下文认知造成极大损害。字段 `TruncateArgumentsInHistory` 与 `ArgumentTruncator` 已删除。
_Avoid_: 历史参数省略（旧机制 `OmitArgumentsInHistory`，整体替换为占位提示文本，已废弃）

**滚动保留结果（History Retention）**：
`ToolFunction` 的可选行为（特性 `HistoryRetentionCount`，`int`，默认 0=不限制）：上下文构建时，已标注工具的历史 `ToolCallRecord` 按 tool 独立滚动窗口--统计该工具在对话历史中的全部调用次数，超过保留个数的部分，最旧的调用（`ToolCallRecord` + 配对 `ToolResultRecord` 成对）在上下文视图中**替换为固定占位**（保留原始 `Id`/`ToolCallId`/`FunctionName`/`Status`，仅 `ArgumentsJson`/`ResultJson` 替换为固定常量，不删除、不改变消息位置），其余调用与正文（`AssistantRecord`）完整保留、不截断。原始记录保留全文供读档恢复与 UI 显示。目的：避免大参数/高频工具膨胀对话历史，同时保证永久区 token 序列稳定（占位 content 固定，后续条目不移位，前缀缓存不被屏蔽删除破坏）。
_Avoid_: 历史参数截断（旧机制 `TruncateArgumentsInHistory`，已废弃）

## 工具 Schema 后置模式

> **已废弃（2026-08-09，superseded by ADR 0041 动态工具静态化）**：wrapper 方案效果很差（注意力提升有限、缓存率低、LLM 从文本 catalog 提取 schema 正确率下降）。tools 数组改回直接传真实 schema，工具表缓存于 `ToolRegistrySystem`。以下术语保留供历史追溯。

**工具 Schema 后置模式（Tool Schema Post-Position Mode）**：
已废弃。曾为工具调用的一种可选模式，由 `ConfigModule` 上的 bool 配置项控制（默认 false）。启用时，API 请求的 `tools` 数组中只放一个 [包装工具](#包装工具wrapper-tool)，真实工具的 schema 以 [工具目录](#工具目录tool-catalog) 消息形式追加在对话历史之后。不启用时走原生 function calling 路径（tools 数组直接传真实 schema）。
_Avoid_: tool catalog 模式（口语化，正式名为工具 Schema 后置模式）

**包装工具（Wrapper Tool）**：
已废弃（代码 `#if false` 封存于 `WrapperToolFunction.cs`）。曾为 [工具 Schema 后置模式](#工具-schema-后置模式tool-schema-post-position-mode) 启用时 API 请求 `tools` 数组中唯一的工具，名称 `call_tool`，参数 `{toolid, arguments}`。
_Avoid_: 代理工具（proxy tool，语义偏差）

**工具目录（Tool Catalog）**：
已废弃。曾为 [工具 Schema 后置模式](#工具-schema-后置模式tool-schema-post-position-mode) 启用时，以 user 角色消息追加在对话历史之后的真实工具参考信息，由接口 `IToolCatalogProvider`（`ToolRegistrySystem` 实现）构建。
_Avoid_: 工具列表（过于宽泛）

## Schema 推导

**参数 schema 推导与协议序列化**：
自建轻量 schema 推导器（`ToolSchemaBuilder`），从 `ToolParameter.Type`（.NET Type）推导 JSON Schema。**仅支持简单字段（string/int/long/float/double/bool/enum）+ 列表（`List<T>`/`IList<T>`/`IEnumerable<T>`）+ 字典（`Dictionary<string,T>`/`IDictionary<string,T>`）**，不支持复杂对象（递归属性）。`ToolFunction` 构造时自动调用 schema 推导填充各参数的 `JsonSchema`，并组装函数级 schema。协议序列化由 `ContextAdapter` 负责：把可见 `ToolFunction` 集合序列化为 OpenAI tools 格式 JSON。不依赖 SK 的 schema 代码，纯自建。

**ToolSchemaBuilder**：
静态工具类，提供两个方法：
- `BuildParameterSchema(ToolParameter)` -> `JsonElement`：从 `Type` 推导单个参数的 JSON Schema
- `BuildFunctionSchema(ToolFunction)` -> `JsonElement`：组装完整 OpenAI function schema（`{name, description, parameters: {type:"object", properties:{...}, required:[...]}}`）
- Type 映射：`string`->`"string"`、`int/long`->`"integer"`、`float/double/decimal`->`"number"`、`bool`->`"boolean"`、`Enum`->`"string"`+enum约束、`List<T>/IList<T>/T[]`->`"array"`+items、`Dictionary<string,T>`->`"object"`+additionalProperties

## 特性标注与反射扫描

**工具特性标注与反射扫描子机制**：
使用特性标注方法为工具函数，配合反射扫描子机制自动生产 `ToolFunction` 实例和 JSON Schema：
- `[ToolFunction(description)]` 特性：标记方法为工具函数，构造参数 `description`（必填），可选属性 `Name`（`string?`，为 null 时用方法名去掉 `Async` 后缀）
- `[ToolParameter(description)]` 特性：标记参数，构造参数 `description`（必填）
- **ToolReflectionScanner**：独立工具类（不继承 `SystemBase`），不附着任何模块。构造函数接收 `Action<ToolFunction>` 回调。负责：扫描目标类型->发现带 `[ToolFunction]` 的方法->提取方法名/参数/返回类型->构造 `ToolFunctionFromMethod`->调用 `ToolSchemaBuilder` 推导 schema->经回调注册。实例类若无无参构造函数（含全默认值参数构造），抛 `InvalidOperationException`（fail-fast）。静态类 target=null。框架启动时扫描到 `FrameworkToolRegistry.Register`，测试中扫描到 `ToolRegistryModule.Register`。
- **特殊参数类型注入**：`ToolFunctionFromMethod` 的参数绑定器把 `CancellationToken` 和 `ToolCallContext` 作为特殊类型处理--两者都不进入 JSON Schema，执行时由框架注入。详见 ADR 0020。
- **ToolResult 返回值识别**：`ToolFunctionFromMethod.InvokeAsync` 解析方法返回值后，若返回值为 `ToolResult` 类型则直接返回（保留 `IsError` 语义），否则序列化为 `ToolResult.Success`。工具方法可 `return ToolResult.Error(...)` 表达失败（内部 catch 后返回，不向框架抛异常）。

## 工具执行流程

**工具调用统一流程（权威参考）**：
从 LLM 响应到下一轮流程的完整链路（ADR 0026 修订）：
1. `ApiRequestSystem` 获得 `AiResponse`
2. `ReplyParseSystem`（附着在 `ConversationModule`）解析 `AiResponse`：(a) 提取助手消息 + N 个 tool_call；(b) 构造 `ConversationRecord` 子类（`AssistantRecord` + N 个 `ToolCallRecord`）；(c) 构造 `ParseResultEntry`（1+2N 消息容器条目），追加到 `ConversationModule`；(d) **为每个 tool_call 写入 `Status=Pending` 的 `ToolResultRecord`**（满足 OpenAI API tool_call->tool_result 配对）；(e) 若无 tool_call -> 本轮结束，等待用户输入信号；(f) 若有 tool_call -> 进入步骤 3
3. `ReplyParseSystem` 调用 `ToolRegistryModule.AllocateLayer()` -> 得到 `layerId`（LLM 指定则用指定的，否则自动分配）
4. `ReplyParseSystem` 为每个 tool_call 创建 `ToolCallHandle`（内含 TCS + 超时 CTS），注册到 `ToolRegistryModule.RegisterToolCall(layerId, toolCallId, handle)`
5. `ReplyParseSystem` 触发 `ToolExecutionSystem`（附着在 `ToolRegistryModule`），调用 `ExecuteLayer(layerId, agent)`（fire-and-forget，无 ct 参数--ct 在 Handle 内）
6. `ToolExecutionSystem` 对每个 Handle 并发执行（fire-and-forget）：(a) 从 Handle 提取 `FunctionName`/`ArgumentsJson`；(b) 经 `GetToolFromAnyProvider` 跨所有 provider 查 `ToolFunction`；(c) 反序列化 `ArgumentsJson` -> 参数字典；(d) 构造 `ToolCallContext`；(e) 【执行阶段】try 调用 `InvokeAsync`，catch 异常转 `ToolResult(Status=Error)`；(f) 构造 `ToolResult`；(g) 【后执行阶段】**更新** `ParseResultEntry` 中的 `ToolResultRecord`（pending->final，异常记录不崩溃）；(h) `Handle.TCS.SetResult(toolResult)`
7. `ToolExecutionSystem` 更新信号投递（`ExecuteHandleAndCheckWakeAsync` 第二段，ADR 0026）：Handle 完成后递增 layer 的 `CompletedCount`，当 `CompletedCount == TotalCount && !IsAsync` 时投递 `LayerCompleteSignal`（携带 `LayerId`）到 `AgentFlowModule` 的 Channel -> `RunFlowSystem` 检查 `FlowState` 判定是否触发新一轮（异步 layer 完成投递 `LayerIdleSignal`）
8. 下一轮流程（阻塞 layer 完成触发）：`ContextBuildSystem` 构建上下文（含已完成的 tool_result，或异步 layer 仍 pending 的 tool_result）-> 发送 API 请求

## 三段式错误处理

**工具执行结果与错误处理--三段式职责划分**：
工具调用流程中的错误按发生阶段划分职责：
- **前解析阶段**（tool_call 生成前）：解析器捕获。LLM 响应格式异常、JSON 反序列化失败等，由 `ReplyParseSystem` 统一处理。
- **执行阶段**（tool 实际执行）：由 TCS 负责捕获。**工具的执行错误本身也是结果**--异常不应向上崩溃，而应记录在 `ToolResult` 中（`IsError=true`）。
- **后执行阶段**（result 构建、新消息生成）：这些是代码错误（bug）。fire-and-forget 模式下 throw 无法真正 fail-fast（变成未观察异常），改为记录不崩溃，保证其他 Handle 不受影响（方案 B）。

**统一错误捕获与处理机制**：
由 `ToolExecutionSystem` 启用和负责，贯穿整个工具调用生命周期。执行恰当的恢复/降级操作以解决错误，而非简单向上抛出。

## ToolCallHandle / ToolResult / ToolCallContext

**ToolCallHandle（工具调用句柄）**：
统一管理单次工具调用的全生命周期，负责返回结果和控制执行流程。由 `ReplyParseSystem` 创建（每个 tool_call 一个 Handle），注册到 `ToolRegistryModule._layers`。`ToolExecutionSystem` 从 `ToolRegistryModule` 获取 Handle 列表执行，完成后通过 `Handle.TCS.SetResult(toolResult)` 投递结果。字段：`FunctionName`+`ArgumentsJson`（替换原 `CallRecord`）+ `Layer`（string，简化模型下始终为 auto layer）+ `OwnerEntry`（`ParseResultEntry`）+ `CancellationToken`（来自 Handle 内超时 CTS，链接父 CT + `CancelAfter(timeout)`）+ `Phase`/`CaughtException`/`Result`（三段式错误处理依赖）+ 内部 `TaskCompletionSource<ToolResult>`。**`IfWait` 字段已删除**（ADR 0024，if_wait 废弃）。是 `ToolExecutionSystem` 的内部控制对象，工具不直接接触。

**ToolCallContext（工具调用上下文）**：
工具的只读执行环境，纯一次性快照。字段：`ToolCallId` + `Arguments`（`IReadOnlyDictionary<string, object?>`）+ `Agent` 引用。构建前生成，调用后销毁，不保留运行时状态。**不含 `CancellationToken`**--`CancellationToken` 作为执行控制层状态放在 `ToolCallHandle`，`ToolFunction.InvokeAsync` 签名为双参数 `(ToolCallContext, CancellationToken)`，执行时从 Handle 取出传入。
**反射式注入**：`ToolCallContext` 与 `CancellationToken` 一样可声明为反射式 `[ToolFunction]` 方法的参数，框架自动注入（不进入 schema）。详见 ADR 0020。

**ToolResult（工具执行结果）**：
表示工具执行的最终结果（无论成功或失败）。sealed 数据类，字段：
- `ToolCallId`（`string`）--与 `ToolCallRecord.ToolCallId` 对应，用于 call-result 配对
- `Status`（`ToolResultStatus`）--执行状态枚举：`Pending`（挂起，工具未完成）/ `Success`（成功）/ `Error`（执行失败）/ `Timeout`（超时）。替代原 `IsError` bool（ADR 0024）
- `ResultJson`（`string`）--结果 JSON payload（成功时为业务数据 JSON，失败时为错误描述 JSON，挂起时为 `{"status":"pending"}`）
- `ErrorMessage`（`string?`）--错误描述文本，仅 `Status=Error` 时有值，供 LLM 理解错误原因
- `ProduceResultRecord(ParseResultEntry ownerEntry)` 方法--产出一条 `ToolResultRecord`（`AuthorRole.Tool`，内容为 `ResultJson`），供写入解析结果类条目

**TCS 管理权属**：
TCS 存储在 `ToolCallHandle` 内，由 `ReplyParseSystem` 创建 Handle 时创建。`ToolExecutionSystem` 从 `ToolRegistryModule._layers` 获取 Handle 列表，执行工具后通过 `Handle.TCS.SetResult(toolResult)` 投递结果。`ToolExecutionSystem` 是唯一执行工具并投递结果的机制。流程唤醒由阻塞 layer 完成投递 `LayerCompleteSignal` + `RunFlowSystem` 检查 `FlowState` 决定（ADR 0026）。

## 阻塞/异步执行机制

**阻塞默认执行（Blocking Default Execution，ADR 0026 取代 ADR 0024 非阻塞）**：
所有工具默认阻塞执行--流程等待阻塞 layer 完成才进入下一轮。`ToolExecutionSystem.ExecuteLayer` 仍保持 fire-and-forget（工具的 `InvokeAsync` 并发执行），但流程在 `ReplyParseSystem` 解析后 return 等待 `LayerCompleteSignal`，不 continue。工具的 `InvokeAsync` 并发运行，layer 所有 Handle 完成后投递一次 `LayerCompleteSignal` 触发新一轮。详见 ADR 0026。

**layer（层级分组）**：
tool_call 的分组标识。**简化模型**：layer 参数不再注入工具 schema，LLM 无法指定 layer。同一次回复的所有 tool_call 共享一个自动生成的 layer，格式为 `auto_{guid前8位}`。所有 Handle 完成后投递一次 `LayerCompleteSignal` 触发新一轮流程。layer 既是分组标识，也是流程控制单位。**阻塞 layer 完成触发流程唤醒**（ADR 0026）。_[归档重构修订 2026-08-18]_ `SetLayerAsync`/`LayerIdleSignal` 已删除（步骤机 R11：grill 问答时序改由 await 保证，不再经 layer 异步标记）。

**layer 生命周期**：layer 创建于工具调用（`AllocateLayer` 或 LLM 指定），随 agent 实例销毁，**无 RemoveLayer 方法**。layer 可跨回复共享，已完成的 layer 残留在字典中（内存泄漏有限，后续可引入定期清理）。

**LayerState（layer 状态）**：
`ToolRegistryModule._layers` 中每个 layer 的状态封装。字段（ADR 0026 新增/变更）：`List<ToolCallHandle> Handles`（已有）+ `int TotalCount`（Handle 总数，layer 创建时为 0，`RegisterToolCall` 递增）+ `int CompletedCount`（已完成 Handle 数，Handle 完成时递增）+ `bool IsAsync`。`IsLayerComplete` 判定改为 `CompletedCount == TotalCount`（无需遍历 Handles）。_[归档重构修订 2026-08-18]_ `SetLayerAsync` 已删除（`IsAsync` 字段保留为历史遗留，不再有标记路径）。

**阻塞 layer（Blocking Layer）**：
默认 layer 类型。所有 Handle 完成时（`CompletedCount == TotalCount && !IsAsync`）投递一次 `LayerCompleteSignal`，触发流程新一轮。

**异步 layer（Async Layer）**：
_已废弃（归档重构 2026-08-18）_：原被 `SetLayerAsync` 标记为异步的 layer（`async_exec` 工具已封存，grill 模式 `AnswerComplete` 曾经 `context.LayerId` 引用 auto layer 标记）。步骤机 R11 后 grill 问答时序改由 await 保证，`SetLayerAsync` 已删除，异步 layer 无标记路径。Handle 完成后仍更新 `ToolResultRecord`（pending->final），但**不投递 `LayerCompleteSignal`**--layer 与 agent 流程脱钩。异步 layer 的 final 结果在下次流程触发时（其他阻塞 layer 完成或用户输入）被 LLM 看到。

**~~`async_exec` 工具~~（已封存，简化模型）**：
简化模型已封存此工具（`#if false`）。同一次回复的所有 tool_call 共享同一 auto layer，全部完成后再启动流程，无需异步声明。_[归档重构修订 2026-08-18]_ `SetLayerAsync`/`LayerIdleSignal` 基础设施已删除（原供 grill 模式内部使用，步骤机 R11 已由 await 保证时序取代）。

**~~ConversationModule 工具可见性贡献~~（已封存，简化模型）**：
原 `ConversationModule` 的 `IToolVisibilityContributor` async_exec 贡献逻辑（ADR 0026）已随 `async_exec` 工具封存（`#if false`）。简化模型下 ConversationModule 不再贡献任何可见工具。

**~~等待层表~~（已废弃，ADR 0026）**：
~~`AgentFlowModule` 持有的 `List<WaitEntry>`~~。已被阻塞默认机制取代--流程控制由 `LayerCompleteSignal` + `FlowState` 去重驱动，不需要显式等待条目。

**~~等待工具（whenAll/whenAny）~~（已废弃，ADR 0026）**：
~~内置框架工具，向等待层表写入 `WaitEntry`~~。曾由阻塞默认 + `async_exec` 取代（ADR 0026）；`async_exec` 随后亦已封存（简化模型）——当前简化模型下同一次回复的所有 tool_call 共享同一 auto layer，全部完成后再启动流程，无任何显式等待/异步声明概念。

## 工具超时机制

**工具超时（Tool Timeout）**：
每个工具可配置超时。`ToolFunction.Timeout` 属性（`TimeSpan?`，null = 使用 `ConfigModule` 全局默认 60s）。`ToolCallHandle` 创建链接 `CancellationTokenSource`（父 CT + `CancelAfter(timeout)`）。超时覆盖整个 Handle 生命周期（从注册到最终结果）。

**委托类工具超时（Delegation Tool Timeout）**：
`ToolFunction.UseDelegationTimeout` 标志（bool，默认 false）。true 时超时读 `ConfigModule.DefaultDelegationTimeout`（默认 20 分钟）而非 `DefaultToolTimeout`。超时解析在 `ReplyParseSystem` 和 `ToolFunction.RestorePendingAsync` 两处分支判断。标记此标志的委托类工具：`SubmitDelegation`/`LoadAgentArchive`/`SubmitInquiry`。读档恢复路径（`AgentHandle.Restore` → 后端 `RestoreAsync`）的 `linkedCts` 也设置 `CancelAfter(DefaultDelegationTimeout)`，与正常路径行为一致（唤醒路径双重超时，两者值相同先触发者取消）。

**超时处理由工具自行负责**：
超时触发 -> `CancellationToken` 取消（统一中止路径，超时与外部取消都走此路径）-> 工具的 `InvokeAsync` 收到取消（`OperationCanceledException` 或协作检查）-> **工具自行处理清理逻辑**：
- 大多数工具：直接中断并销毁相关资源，返回 `ToolResult(Status=Timeout)`
- `SubmitDelegation`：取消时**归档**子 Agent（而非仅销毁，保留状态供未来唤醒），返回 `ToolResult(Status=Timeout)`
- 若工具未捕获 `OperationCanceledException`，`ToolExecutionSystem` 捕获并写入 `Status=Timeout`

**超时配置**：
- `ToolFunction.Timeout`（`TimeSpan?`）--null = 全局默认
- `ToolFunction.UseDelegationTimeout`（bool）--true 时读委托默认超时
- `ConfigModule.DefaultToolTimeout`--全局普通工具默认超时（60s）
- `ConfigModule.DefaultDelegationTimeout`--委托类工具默认超时（15 分钟），四层配置可覆盖
- ~~`async_exec`：`Timeout.Infinite`~~（已封存，简化模型）
- `SubmitDelegation`/`LoadAgentArchive`/`SubmitInquiry`：`UseDelegationTimeout=true`，读 `DefaultDelegationTimeout`

## 流程唤醒信号

**layer 完成信号（LayerCompleteSignal，ADR 0026）**：
携带 `LayerId`，语义为"一个阻塞 layer 的所有工具已完成"。阻塞 layer 的最后一个 Handle 完成时投递到 `AgentFlowModule` 的 Channel。`RunFlowSystem` 收到后检查 `FlowState` 判定是否触发新一轮。异步 layer 完成不投递（投递 `LayerIdleSignal` 回到空闲态）。

**流程唤醒判定（ADR 0026）**：
- `RunFlowSystem` 在 `ReplyParseSystem` 解析后：无工具调用 + 无未完成阻塞 layer -> FlowIdle；否则 -> 等待 `LayerCompleteSignal`
- 收到 `LayerCompleteSignal` -> `_flowState == FlowState.Idle` -> 忽略（陈旧信号）；非 Idle -> 触发 while 循环
- `ParseResult` 仅保留 `HasToolCalls` + `Entry`。等待状态由阻塞 layer 信号驱动，不在 `ParseResult` 中。

## 工具读档恢复

**工具读档恢复（Tool Restore on Load，ADR 0027）**：
读档检测到 pending 工具时，按工具恢复策略（`RestoreStrategy`）分流恢复：
- `Normal`（默认）：调 `ToolFunction.RestorePendingAsync` 虚方法，默认实现 = 用 `ToolCallRecord` 重建 `ToolCallHandle`（新建 TCS/CTS，OwnerEntry 指向已反序列化的 `ParseResultEntry`）-> 注册到 layer（LayerId 从阻塞执行表取）-> 走 `ToolExecutionSystem.ExecuteLayer` 正常路径重新执行 `InvokeAsync`。信号投递由 `ToolExecutionSystem` 按 `LayerState.IsAsync` 自动处理（阻塞 layer 完成投递 `LayerCompleteSignal`，异步不投递）。异步工具重试与 `RunAsync` 同时进行，只是与流程脱钩。
- `Delegation`：委托工具（`SubmitDelegation`）标记此策略，**不**调 `RestorePendingAsync`（不重建 Handle 重新执行--会创建新子 Agent 后端），而是经 `AgentHandle.Restore` 读档子 Agent + 经后端 `RestoreAsync` 继续工作周期（职责归后端专属 System，见 [委托后端体系](../CONTEXT-delegation.md)）。

**恢复策略（RestoreStrategy，ADR 0027）**：
`ToolFunction` 枚举属性（`Normal`/`Delegation`，默认 `Normal`），`ToolFunctionAttribute` 加 `RestoreStrategy` 命名参数。反射扫描时传入 `ToolFunctionFromMethod`。读档恢复编排（`AgentHandle.Restore()`）按策略分发恢复路径。委托工具不覆写 `RestorePendingAsync` 虚方法，仅靠 `RestoreStrategy` 标记分流。

**不做错误重试（ADR 0027）**：
工具执行错误直接作为 `ToolResult(Status=Error)` 传给 agent，agent（LLM）看到错误后自行用新工具调用重试。框架不引入自动重试/`MaxRetries`/重试循环--错误恢复是 LLM 的决策职责，不是框架的执行职责。

**`ToolCallContext.LayerId`（ADR 0027，扩展 ADR 0020）**：
`ToolCallContext` 加 `LayerId` 字段（从 `ToolCallHandle.Layer` 注入），反射式注入参数不进 schema。工具执行时可感知自身 layer--委托工具（`SubmitDelegation`）据此把 layerId 写入 `ReportModule.LayerId`，建立委托 layer ↔ ReportModule 关联，供读档恢复编排投递父侧 `LayerCompleteSignal`。

## 术语区分

**委托 vs CSDelegate**：
项目领域概念"委托"指 agent 间委托-汇报机制（`DelegationModule` 等）。提到 C# 语言层面的委托类型（`Func<>`/`Action<>` 等）时，必须用 "CSDelegate" 而非"委托"，避免术语冲突。

## 内置基础工具

**FileWindowModule（文件阅读窗口模块）**：
动态创建的普通模块，每个打开的文件阅读窗口对应一个实例。继承 `ModuleBase`，同时实现 `IContextContributor`（窗口内容以 User 角色消息注入 `document` section，构建优先度 200）和 `IToolVisibilityContributor`（按状态贡献 `AdjustFileWindow`/`CloseFileWindow` 可见性）。运行时由 `OpenFileWindow` 工具创建，经 `ModuleBase.Register` + 两个贡献者注册进入 Agent；`CloseFileWindow` 从三处注销，窗口元数据（文件名、行范围、关闭原因）在工具返回值中返回。**状态机**（`FileWindowState` 枚举，替代 bool）：`Created`（未加载）-> `Active`（内容注入+追踪）<-> `Stale`（追踪失败，内容仍注入+警告）。工具可见性按状态：Active -> {Adjust, Close} / Stale -> {Close} / Created -> {}。**Build 时自动追踪文件变更**（仅 Active 状态）：每次 `Build()` 调用 `ContentMatcher.TryMatch` 尝试在文件中定位窗口原始内容，精确匹配（去空白子串搜索）成功则仅更新行号；模糊匹配（k-mer k=5 倒排索引 + 种子聚类）成功则更新内容+行号；全部失败（相似分 < 0.5）标记 `Stale`，后续 Build 跳过文件 I/O。Stale 窗口的 `FormattedContent` 含 `status=stale` 标注 + 警告行；`AdjustFileWindow` 对 Stale 窗口返回错误。**窗口调整约束**（2026-08-13）：`AdjustFileWindow` 仅允许扩大（新范围包含旧范围，超集）或缩小（新范围为旧范围子集）；与当前范围无包含关系的"移动"（含单行重叠跳转）被拒绝并提示改用 `OpenFileWindow` 新开窗口——防止 agent 用单个窗口来回移动制造信息丢失与调整死循环。无 System。
_Avoid_: 文件窗口（file window，口语化，正式名为 FileWindowModule）

**LintTools（静态语法检查工具集）**：
静态类，位于 `Orange.Ams.Tools.BuiltIn` 命名空间，`[ToolPackage("basis")]`。提供 2 个工具（`LintCode` 单/多文件 + `LintDirectory` 目录递归，均 `TimeoutSeconds=120`），agent 修改代码后自查语法，提高编程准确率。语言分发：C#(.cs)/.csx 用 Roslyn（单文件语法级；多文件编译级按 csproj 分组独立编译、补全项目源码、csproj 感知引用集——框架引用仅取运行时目录 + NuGet 递归依赖 + ProjectReference 目标项目编译产物 dll（目标未构建时把其全部源码补全到编译单元，dll 与源码二选一避免 CS0436，ProjectReference 传递闭包防环），按程序集简单名跨源去重，注入 ImplicitUsings global using + Nullable，消除跨命名空间/引用误报，引用类错误码 CS0246/CS0234/CS1061 等归类标注"可能缺少项目引用"；无 csproj 组编译单元 = 请求文件所在目录及子目录全部 .cs（排除归属某 csproj 的文件）；.csx 脚本编译）；外部语言（TS/JS/Python/C/C++/Go/Rust/Java）优先调用已安装工具链（tsc/node/python/gcc/g++/go/rustc/javac，Go 单文件 go vet 包上下文失败降级 gofmt -e），工具链缺失降级内置轻量检查；HTML 用 HtmlAgilityPack 解析、CSS 内置轻量。输出结构化 JSON：`summary`（errorCount/warningCount/fallbackCount/timedOutCount）+ `results[]`（file/mode/language/timedOut/diagnostics[]，每条含 line/column/severity/message/rule/code，code 空值归 ""）；`results[]` 与各 `diagnostics[]` 经[键名剥离](#键名剥离keystripper)压缩（对齐 SearchFile 风格）；序列化后整体超过 2000 字符 → 返回错误 + 统计（涉及文件数/错误数/警告数/按错误码分布 top10），不输出诊断正文。`mode` 三值：`full`（CLI 完整）/`fallback`（CLI 缺失降级）/`builtin`（HTML/CSS 本就内置）。检查路径限制工作区内（对齐 BasicTools 路径校验）。CLI 查找自实现（PATH 遍历 + 平台扩展名 + tsc 的 node_modules\.bin + 静态缓存）。15 个角色（含 CodeImplementationRole/CodeAnalyzerRole/GeneralBusinessRole/规划者/验收者等）白名单含 `basis_LintCode`/`basis_LintDirectory`；CodeImplementationRole 提示词含"修改后先 LintCode 自查再构建/测试"约束。

**BasicTools（内置基础工具集）**：
静态类，位于 `Orange.Ams.Tools.BuiltIn` 命名空间。提供 12 个基础工具（文件窗口 3 + 文件编辑 2 + 目录 3 + 搜索 2 + 信息 1 + Shell 1），用 `[ToolFunction]` 标注，框架启动时经 `ToolReflectionScanner` 扫描注册到 `FrameworkToolRegistry`。不持有状态，所有运行时信息（WorkspaceRoot、模块注册）从注入的 `ToolCallContext.Agent` 获取。工具内错误 catch 后返回 `ToolResult.Error`（不抛异常）。`WriteFile`/`ReplaceInFile`/`DeleteFile` 在修改成功后经 `FileHistoryModule.ApplyOperation` 投递[文件操作](#文件操作fileoperation)（可逆原子操作类，模块不存在时跳过，不阻塞文件操作）。`ExecuteShell` 的文件修改不纳入文件操作记录。

**ModalityTools（模态工具集）**：
静态类，位于 `Orange.Ams.Tools.BuiltIn` 命名空间。提供 4 个模态工具（`LoadImage`/`CloseImage` + `LoadAudio`/`CloseAudio`），用 `[ToolFunction]` 标注，经 `ToolReflectionScanner` 注册到 `FrameworkToolRegistry`。`LoadImage`/`LoadAudio` 从文件路径读取数据，创建 [模态上下文模块](../Context/CONTEXT.md)（`ImageContextModule`/`AudioContextModule`），**四处注册**到 Agent（`ModuleBase.Register` + `IContextContributor` + `IToolVisibilityContributor` + `IExtendedModalityContributor`），返回 `modalityGuid` 给 LLM。`CloseImage`/`CloseAudio` 按 GUID 查找模块，**四处注销**。工具内错误 catch 后返回 `ToolResult.Error`（不抛异常）。

**DynamicToolModule（动态工具注册表）**：
Agent 级普通模块（按需创建），存储 [包装工具](#工具分类注册维度) 和其他动态生成或注册的工具。实现 `IToolProvider` 接口。持 `Dictionary<string, ToolFunction>` + `Lock`。由 MCP 相关逻辑控制注册/注销。创建时由调用方调 `agent.ToolRegistry.RegisterProvider(module)`。无 System，无归档（运行时概念）。具体哪些工具归此类待定（先留骨架）。

**McpConnectionModule（MCP 连接管理模块）**：
Agent 级普通模块（按需创建），管理 Agent 级的 MCP Server 连接 + MCP Prompts + MCP 工具存储。实现 `IToolVisibilityContributor`（`GetVisibleTools` 返回已加载 MCP 工具名集合）和 `IToolProvider`（`GetTool`/`GetAllTools` 返回 `McpToolAdapter` 实例）。内部 `Dictionary<string, ToolFunction>` 存储 MCP 工具。由 `McpLoader` 控制注册/注销：`LoadAsync` 创建模块时调 `RegisterProvider` + `RegisterVisibilityContributor`，`Unload` 移除模块时调 `UnregisterProvider` + `UnregisterVisibilityContributor`。归档持久化已连接 serverId 列表（网络连接不序列化，读档后 `ReconnectAsync` 重连）。

**ImageContextModule（图片上下文模块）**：
动态创建的普通模块，每个加载的图片对应一个实例。继承 `ModuleBase`，同时实现 `IContextContributor`（phase 1 注入占位 message，构建优先度 210）、`IExtendedModalityContributor`（phase 2 返回含图片数据的 [拓展模态条目](../Context/CONTEXT.md)）和 `IToolVisibilityContributor`（贡献 `CloseImage` 可见性）。运行时由 `LoadImage` 工具创建，**四处注册**进入 Agent；`CloseImage` **四处注销**。模块持 `ModalityGuid`（创建时生成）、`ImageData`（`byte[]`）、`MimeType`、`FilePath`。Phase 1 注入占位 message 时携带 GUID + `modality_vision` 标签，优先 `InsertAfter` 到 conversation section 中对应 `ParseResultEntry` 之后，降级 `Inject` 到 document section。Phase 2 返回 `ExtendedModalityEntry`（`ModalityInterfaceType = typeof(IVisionCapable)`）。归档持久化全部字段（`ImageData` 以 base64 编码）。无 System。`[ContextContributor(210)]` 标注构建优先度。

**AudioContextModule（音频上下文模块）**：
动态创建的普通模块，结构完全对称于 [ImageContextModule](#imagecontextmodule图片上下文模块)。持 `AudioData`（`byte[]`）替代 `ImageData`，占位 message 携带 `modality_audio` 标签，Phase 2 返回 `ExtendedModalityEntry`（`ModalityInterfaceType = typeof(IAudioCapable)`），贡献 `CloseAudio` 可见性。`[ContextContributor(211)]` 标注构建优先度。无 System。

**DocWriteTools（主 agent 文档写入工具集）**：
静态类，位于 `Orange.Ams.Tools.BuiltIn` 命名空间，`[ToolPackage("doc-write")]`。提供 2 个工具（`WriteDoc` 全写 + `ReplaceInDoc` 补丁替换），给"无编辑"的主 agent 提供受限文档写入能力，免去其产出文档必须走委托的损耗。路径校验走 `ToolHelpers.RequireInsideDocArea`——仅 `.md`/`.txt` 后缀 + 仅 [文档区](#文档区doc-area)（排除工作区四文档 USER/PROJECT/COMMUNICATION/RULE.md）。可见性由 [DocWriteVisibilityContributor](#docwritevisibilitycontributor) 承载（非 Role 白名单）。写入成功后经 `FileHistoryModule.ApplyOperation` 投递 [文件操作](#文件操作fileoperation)（支持撤销）。工具内错误 catch 后返回 `ToolResult.Error`。

**文档区（Doc Area）**：
主 agent 文档写入工具（`doc-write`）允许写入的物理路径集合——`.ams/context/`（CONTEXT，递归）、`.ams-docs/`（需求/实现文档，递归）、工作区 `docs/` 及子目录（递归）、工作区根目录（仅直属文件）。外加后缀白名单 `.md`/`.txt` 与四文档排除，构成 doc-write 的安全边界。与 [CONTEXT 包装工具](../CONTEXT-grill.md)（限制 `.ams/context/`、索引式）正交——doc-write 是通用路径式的宽文档区写入，包装工具是 CONTEXT 专用写入。
_Avoid_: 工作区文档（此名专指 USER/PROJECT/COMMUNICATION/RULE 四文档，属文档区排除项）

**DocWriteVisibilityContributor（doc-write 可见性贡献者）**：
轻量 `IToolVisibilityContributor`（非 ModuleBase，无状态无归档），`GetVisibleTools()` 返回 `doc-write_WriteDoc`/`doc-write_ReplaceInDoc`。在 `OrangeApp.RegisterMainAgentDelegationCapabilities` 注册到主 agent 的 `ToolRegistry`（新建 + 读档共用）。因只挂在主 agent、且独立于 Role 切换（不依赖 `ExtraAllowedToolNames`——后者 `ApplyRole` 会清空），故天然满足"主 agent 可见、子 agent 不可见、LPP 阶段切换保持"。

**键名剥离（KeyStripper）**：
工具结果返回前的文本压缩机制——将数组中结构一致（键名集合相同 + 对应键值类型一致）的对象合并为 `{keys, values}` 大对象，减少重复键名占用的文本量。规则：仅顶层数组的 JsonObject；同结构 ≥5 个合并；字段数 ≤4 全部剥离（values=纯值数组）、>4 剥离最长 3 个键名（单值前置 + 其余键值对对象尾随）。实现于 `Orange.Ams.Serialization.KeyStripper`，由 `FileFindTools`/`FileOpTools`/`FileHistoryTools`/`LintTools` 等工具在返回前调用。
_Avoid_: 字段压缩（歧义）、键名优化

**滚动截断（Rolling Truncation）**：
`ListFileOperations` 工具返回单文件操作摘要时的输出收缩——按 [文件操作](#文件操作fileoperation) 时间从新到旧贪婪累计，[键名剥离](#键名剥离keystripper) 后 JSON 长度达到 2000 字即停止，丢弃更旧条目（不再报错）。仅作用于单文件场景的输出；区别于 [文件操作栈](#文件操作栈filestack) 的条数滚动清理（`MaxStackSize=20`，Push/Save 裁剪最旧）。
_Avoid_: 滚动储存（口语化）、滚动清理（已指条数裁剪，避免混用）

## 文件编辑撤销

**编辑快照（EditSnapshot）**：
模块可变字段的状态序列化，供桥接层编辑策略注册表匹配 + 渲染编辑 UI。由 `IExternallyEditable.WriteSnapshot`/`ApplySnapshot` + `EditSnapshotWriter`/`EditSnapshotReader` 实现。语义是"应用新数据"（仅可变字段），与归档的"重建"语义分离。
_Avoid_: 快照（上位词，需加前缀区分）、模块状态备份

**文件操作（FileOperation）**：
对单个文件的一次可逆原子操作。条目不含路径（路径由所属文件操作栈承载）。操作类型：`Write`（全量写入）/`Replace`（唯一替换）/`Delete`（删除）/`ExternalPatch`（外来修改补丁）+ 4 种对应逆操作（`Undo*` 前缀）。`GetInverse()` 推导逆操作（Replace 参数互换、Write 按 Patch 区分恢复/删除、Delete/ExternalPatch 依赖 Patch）。携带元数据：`OpId`/`AgentId`（产生操作的 agent）/`DelegationId`（委托归属，非委托操作可空）/`ToolName`（来源工具名，旧镜像可空降级推导）/`Timestamp`。逆操作继承原操作归属（AgentId/DelegationId/ToolName）。
_Avoid_: 文本操作（口语化，正式名为文件操作）

**文件操作栈（FileOperationStack）**：
单个文本文件的 undo/redo 双栈 + [预期状态](#预期状态lastknownstate)。栈顶在末尾（追加=入栈、RemoveAt(Count-1)=出栈）。容量 20（`MaxStackSize`，Push 时自动滚动清理）。`LastKnownState` 由操作栈推导的磁盘内容预期值，`Push` 时同步更新；`Replace`/`UndoReplace` 在未跟踪（null）时拒绝入栈。纯数据结构，不做 IO/锁（由文件操作存储实现）。
_Avoid_: 文本操作栈（口语化，正式名为文件操作栈）

**预期状态（LastKnownState）**：
文件操作栈推导的磁盘内容预期值——[外来修改补丁](#外来修改补丁externalpatch)检测的对比基准。null 表示未跟踪（文件未被框架编辑过）或 Delete 后预期文件不存在。每次操作入栈时同步更新为操作应用后的预期内容。
_Avoid_: 最后操作快照、最后一次修改的快照

**外来修改补丁（ExternalPatch）**：
框架检测到磁盘最新文本与 [预期状态](#预期状态lastknownstate) 不一致时自动生成的记录操作——Content=磁盘最新文本，Patch=检测前预期文本。用于追溯 agent 之外（其他 agent/用户/外部进程）对文件做出的修改。可撤销（逆操作恢复检测前文本）。首编基线（未跟踪文件首次编辑）不产生 ExternalPatch——直接以磁盘全文初始化预期状态。
_Avoid_: 快照补丁操作、外部修改补丁

**文件操作存储（FileOperationStore）**：
file-ops 持久化存储——per-file 文件操作栈的磁盘镜像存储。镜像布局：`{workspaceRoot}/.ams/file-ops/{工作区相对路径}.json`（相对路径分隔符统一正斜杠），json 为权威数据源。per-file 锁（object + C# lock）+ 原子写（临时文件 + File.Move）+ 损坏容错（Load→null 不抛异常）+ workspace 外路径拒绝。无内存缓存，每次读-改-写锁内全量读盘。
_Avoid_: 文件操作仓库、FileOperationRepository

**文件操作镜像（file-ops mirror）**：
文件操作存储写入的镜像文件——`{workspaceRoot}/.ams/file-ops/{工作区相对路径}.json`。文件首次被编辑时按工作区相对目录生成镜像目录与同名 json，每次操作入栈后持久化。
_Avoid_: 目录镜像、历史目录

**委托级撤销（Delegation-level Undo）**：
父 agent 可用的批量撤销能力——按 `DelegationId` 撤销某次委托产生的全部文件操作（跨文件，从各文件操作栈栈顶向下连续扫描）。支持 `recursive`：沿活跃委托树 DFS 收集直接 + 全部后代委托的 DelegationId 一并撤销（递归到底层无委托的子 agent）；`recursive=false` 仅直接委托。单 agent 撤销工具仅能撤销自身（AgentId 匹配）产生的操作。
_Avoid_: 委托撤销（歧义，与撤销委托本身混淆）

**撤销作用域（Undo Scope）**：
批量撤销/重做工具的授权边界——调用 agent 可操作的操作集合 = 自己直接产生的操作 + 自身及全部后代委托（递归到底层）产生的操作（即"自身委托子树"）。按 AgentId 集合判定：caller.Id ∪ 委托子树全部叶子 agent 的 Id。根 agent（无父委托）的委托子树 = 全体，天然全局。仅覆盖活跃委托树（AgentRegistry 中的 agent），已归档/销毁后代的委托链不参与自动收集。
_Avoid_: 全局撤销（歧义，需区分根 agent 全局 vs 子 agent 子树）

**批量撤销（BatchUndo）**：
按筛选条件批量撤销的独立工具——参数 `pathPrefix`（路径前缀，匹配目录树）+ `before` / `from~to`（时间范围），可单独或组合；只给路径=撤销该目录树各文件全部现存操作；只给时间=按[时间点语义](#时间点语义before)全局撤销；组合=路径内 + 时间筛选。受[撤销作用域](#撤销作用域undo-scope)约束，按全局 LIFO 执行，作用域外操作跳过并报告。
_Avoid_: 全局撤销工具（具体工具名，正式名为批量撤销）

**时间点语义（before）**：
栈模型约束下"撤销某时间点之前的所有操作"的语义转化——`before = T` 即撤销 `timestamp >= T` 的全部操作，回到 T 时刻的全局状态（per-file 栈仅支持后进先撤销，被 T 之后操作覆盖的历史无法单独撤出）。受 `MaxStackSize = 20` 滚动裁剪限制，仅覆盖现存记录。

**~~文件快照（FileSnapshot）~~（已废弃，由文件操作体系取代）**：
~~文件修改前的磁盘内容备份，供撤销恢复。~~已被 [文件操作](#文件操作fileoperation) 体系取代——`ExternalPatch` + [预期状态](#预期状态lastknownstate) 覆盖了"修改前内容备份"职责，且多出可逆性、委托归属、持久化镜像能力。源文件 `FileSnapshotModule`/`FileSnapshotTools` 已删除。

**~~FileSnapshotModule（文件快照模块）~~（已废弃）**：
~~常驻普通模块，Agent 构造时自动注册。~~随文件快照体系一并退役，从 `Agent.cs` 移除注册。

**~~FileSnapshotTools（文件快照工具集）~~（已废弃）**：
~~静态类，提供 ListFileSnapshots/UndoFileChange。~~随文件快照体系一并退役，从 `OrangeApp` 移除注册。

## UI 测试员工具

**窗口聚焦（Window Focus）**：
UITester 的操作前置状态。Agent 通过 FocusWindow 工具选择一个窗口作为操作目标（存储句柄，不强制前置），启动实时截图循环。聚焦期间，所有截图和坐标操作均基于该窗口的客户区（GetClientRect，不含标题栏）。未聚焦时截图和操作工具拒绝执行。截图使用 PrintWindow（系统级，不需要窗口在前台），输入使用 PostMessage（窗口级，不需要窗口在前台）+ SetForegroundWindow 降级。

**实时截图循环（Live Screenshot Loop）**：
窗口聚焦后启动的后台持续截图任务，每 0.5 秒使用 PrintWindow 截取聚焦窗口客户区（不含标题栏）存入环形缓冲区（最多 5 张，超出删最旧）。持续运行直到 agent 关闭窗口聚焦。

**归一化坐标（Normalized Coordinate）**：
UITester 专用坐标系统。Agent 回复 (0-1000, 0-1000) 的坐标，工具内部换算到聚焦窗口客户区（GetClientRect）的相对像素坐标。(0,0) = 客户区左上角，(1000,1000) = 客户区右下角。客户区不含标题栏，与截图范围一致（所见即所操作）。
_Avoid_: 绝对坐标（像素坐标）、屏幕坐标
