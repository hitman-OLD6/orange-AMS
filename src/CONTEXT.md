# 核心架构术语表

Agent-Module-System（AMS）架构的核心术语定义。采用类 ECS（Entity-Component-System）模式，将 agent 的生命周期管理、数据维护和业务逻辑分离到三个正交维度，限制复杂度扩散到模块层导致紧耦合。

> **子领域 CONTEXT 索引**：本文件仅涵盖核心架构概念。各子领域的详细术语定义见各自的 CONTEXT 文件：
> - 上下文构建管线 → [`Context/CONTEXT.md`](Context/CONTEXT.md)
> - 工具体系 → [`Tools/CONTEXT.md`](Tools/CONTEXT.md)
> - AI 服务机制 → [`AiService/CONTEXT.md`](AiService/CONTEXT.md)
> - 核心流程 → [`Systems/CONTEXT.md`](Systems/CONTEXT.md)
> - 桥接层机制 → [`Bridges/CONTEXT.md`](Bridges/CONTEXT.md)
> - 委托与交互体系 → [`CONTEXT-delegation.md`](CONTEXT-delegation.md)
> - 存档/读档/归档/唤醒 → [`CONTEXT-archive.md`](CONTEXT-archive.md)
> - Grill 模式与任务知识库 → [`CONTEXT-grill.md`](CONTEXT-grill.md)
> - App 层封装与层级配置管理 → [`CONTEXT-configuration.md`](CONTEXT-configuration.md)

## 三层基础概念

**Agent**：
框架内的生命周期单位，本身是模块容器，持有基础模块。负责生命周期管理。
_Avoid_: 实例（instance）、会话（session）

**Module（模块）**：
数据容器 + 基础设施提供者。方法只能访问自己的逻辑和字段，或访问作为参数传进来的其他模块。包含数据维护方法（如写入对话 entry）和序列化能力，不含跨模块业务逻辑。
_Avoid_: 组件（component）、部件

**System（机制）**：
附着于模块之间的实际业务执行者，承载具体业务逻辑。接收需要的模块作为参数执行操作，不持有跨模块状态。
_Avoid_: 服务（service）、管理器（manager）、控制器（controller）

## 模块三层分类

**核心模块（Core Module）**：
agent 身份的一部分（"agent 是什么"），构造时绑定，agent 直接引用。缺失则 agent 不完整。预想有：配置模块、role 模块、指令模块、上下文管理模块、对话历史模块、agent 流程模块。
_Avoid_: 内置模块（built-in module）

**框架模块（Framework Module）**：
框架基础设施（"agent 能用什么基础设施"），运行时由框架注入，agent 直接引用。提供框架级能力，不属于 agent 身份。
_Avoid_: 基础模块（base module）

**普通模块（Module）**：
业务数据载体（"agent 知道什么数据"），运行时按需注册到 Agent 容器（经 `ModuleBase.Register`），agent 不持有强类型引用（通过 `GetModule<T>()` / `GetModules<T>()` 查询）。职责不限--任何数据信息都可以用普通模块承载。普通模块是纯数据 + 贡献者服务（实现 `IContextContributor` / `IToolVisibilityContributor`），不附着 System；若需贡献上下文或工具可见性，另行注册到对应注册维护模块。
_Avoid_: 业务模块（business module）、上下文模块（context module，此名专指对上下文有贡献的普通模块集合）

**桥接模块（Bridge Module）**：
agent 与外界（命令行/GUI/嵌入应用/存档等）的交互反腐蚀层，是核心流程的外延。运行时动态注入（不在 `AgentOptions` 构造时绑定），由应用（Playground/宿主程序）向 agent 挂载。双重身份：对内是 agent 的桥接模块（注册到 agent 容器，与普通模块注册方式一致），对外是外部程序操作 agent 的句柄和接口。依赖抽象通讯协议（DataFlow 广播）与核心流程通讯--核心流程产生事件经 DataFlow 广播，桥接模块的 System 订阅消费；桥接模块的 System 调用核心模块公开方法投递输入。agent 不感知桥接模块的数量，可挂载多个（如命令行 + 存档监听器并存）。桥接模块不贡献上下文，不参与上下文构建管线。
_Avoid_: 交互模块（interaction module，此名专指未来可能的核心内交互机制）、宿主模块（host module）

**模块五层分类**：
模块分为核心模块、框架模块、普通模块、桥接模块、后端模块五类，对应四条注册路径：核心/框架模块经 `Agent.RegisterCoreFrameworkModule`（internal，构造期，调 `CreateSystems`），桥接模块经 `Agent.RegisterBridgeModule`（public，运行时挂载，调 `CreateSystems`），普通模块经 `ModuleBase.Register`（public，运行时按需，不调 `CreateSystems`），后端模块经 `Agent.RegisterBackendModule`（internal，运行时按需，调 `CreateSystems`）。普通模块是纯数据 + 贡献者服务，不附着 System；核心/框架/桥接/后端模块可附着 System。详见 ADR 0032。

**后端模块（Backend Module）**：
第五分类模块。委托后端的承载者，运行时多实例，挂载后生成专属 System。抽象基类 `BackendModuleBase : ModuleBase`（无成员标记类），与 `CoreModuleBase`/`FrameworkModuleBase`/`BridgeModuleBase` 平行。`DelegationBackendModule : BackendModuleBase` 是其主要实现。委托后端模块承担执行状态+汇报数据+IContextContributor(HasReport 时优先定位注入到 conversation section 对应工具调用之后，无定位目标时回退 delegation section)+IToolVisibilityContributor(唤醒门控)全职责，合并原 `ReportModule` 职责。现有子类：`SubAgentBackendModule`（子 Agent 后端）、`GrillBackendModule`（grill 委托后端，持临时父引用+配对信号，详见[Grill 模式](CONTEXT-grill.md)）、`InternalDelegationBackendModule`（内部委托后端）。

**模块分类与贡献者交叉**：
模块分类（核心/框架/普通/桥接/后端）与贡献者角色（上下文贡献者/工具可见性贡献者）不互斥。一个模块可以同时是核心模块（agent 身份）和上下文贡献者。如 role 模块注册到 agent 容器（作为核心模块必填引用），同时注册到上下文管理模块（作为上下文贡献者贡献角色提示词消息）。桥接模块通常不兼任贡献者。

## System（机制）设计

**机制附着（System Attachment）**：
System 是显式声明的类，附着在模块上。模块作为 System 的宿主点，一个模块可附着多个 System。模块持有附着的 System 引用。System 是 agent 级对象（不是框架级服务），默认持有 `Agent Owner` 引用，构造时由 `ModuleBase.CreateSystems(Agent owner)` 注入。模块在 `CreateSystems` 时把创建的 System 存为强类型公开属性，其他 System/类通过模块属性直接访问。`ModuleBase` 另提供 `GetSystem<T>()` 备用方法。
_Avoid_: 框架级服务（framework service）、机制注册表（system registry）、机制容器（system container）

**机制工厂（System Factory）**：
机制提供工厂类，框架在运行时生成 System 实例并注入到宿主模块。工厂由框架管理，根据当前模块配置生成合适的 System。机制为纯运行时类，每次新建或重建 agent 时由模块的 `CreateSystems()` 虚方法自声明生成。
_Avoid_: 机制提供者（system provider）

**胶水代码（Glue Code）**：
System 作为模块间的业务胶水，可以直接引用其他模块（突破模块只能访问自身+参数的限制）。System 承载跨模块业务逻辑，模块保持纯数据+基础访问器。

**机制调用（System Invocation）**：
System 内部方法可以直接调用（System 主动驱动业务），也可以由模块调用（模块委托给附着的 System）。两种调用方式并存。

**无状态机制（Stateless System）**：
System 尽量不持有状态，状态都由模块承载。System 是无状态的业务逻辑执行者。若必须持有执行状态，应评估是否该将状态提取为模块。

## 注册表模式

**注册维护模块（Registry Module）**：
持有注册表数据结构（如字典），提供增删查基础方法的模块。是注册条目的权威容器。如 ToolRegistryModule、上下文管理模块。
_Avoid_: 注册表（registry，作为独立对象）、管理器（manager）

**注册条目模块（Registry Entry Module）**：
每个注册条目本身封装为模块，注册到对应的注册维护模块内部。如每个 Role 定义是一个模块。
_Avoid_: 条目（entry，作为纯数据）、定义（definition，作为纯数据）

> **修订（工具调用 grill 2026-06-29）**：工具注册表不遵循"注册条目模块"模式。工具是框架级函数而非 agent 级数据载体，不封装为模块，直接以 `ToolFunction` 实例注册到 `ToolRegistryModule` 的字典中。
>
> **修订（委托 grill 2026-07-03）**：Role 注册表和委托注册表也不遵循"注册条目模块"模式。Role 定义（`RoleDefinition`）和委托定义（`DelegationDefinition`）都是框架级纯静态数据，由框架维护全局注册表，不封装为模块。Agent 不感知 Role 列表--Role 被后端定义引用（`SubAgentBackendDefinition.BoundRoleId`），发起委托时由框架使用后端定义指定的 Role 构造子 Agent 的 `RoleModule`。详见 ADR 0032。

**注册功能机制（Registry System）**：
附着在注册维护模块上的 System，提供注册业务逻辑（如搜索、可见性聚合、动态加载等）。数据维护在模块，业务逻辑在机制。

**统一注册表模式**：
ToolRegistry 和上下文管理模块采用"注册维护模块 + 注册功能机制"封装。Role/委托定义不遵循此模式--它们是框架级纯静态数据，由全局静态注册表维护（详见"框架级定义"）。

## Agent 模块容器

**模块容器（Module Container）**：
agent 本身是模块容器，维护所有顶层模块的注册表。提供 `GetModule<T>()` 泛型查询方法（返回最早注册的单个模块），`GetModules<T>()` 返回所有匹配模块（支持同类型多实例）。
_Avoid_: 模块管理器（module manager）、模块注册表（module registry，此名专指注册维护模块）

**核心/框架模块必填引用**：
agent 构造函数要求传入所有核心模块和框架模块实例作为必填依赖（聚合为 `AgentOptions` 参数类）。构造时统一注册到 agent 容器，同时 agent 持有这些模块的强类型非空引用字段。核心模块和框架模块在 agent 内单实例。普通模块在构造后按需注册到 agent 容器或对应注册维护模块。

## 核心模块清单

**配置模块（ConfigModule）**：
核心模块，**层级合并配置快照视图**（ADR 0029）。持 `Dictionary<string InstanceId, ConfigBase>`（按模块实例 ID 分节的最终合并配置，外部只读）+ agent 级特例覆盖字段。属性（`WorkspaceRoot`/`DefaultToolTimeout`/`DefaultDelegationTimeout` 等）转发到快照取值，工具访问路径不变（`Owner.Config.WorkspaceRoot`）。`DefaultDelegationTimeout` 为委托类工具（SubmitDelegation/LoadAgentArchive/SubmitInquiry）的默认超时（20 分钟），四层配置可覆盖。配置获取由附着的 `ConfigSystem` 负责（不主动获取）。agent 构造时绑定，是 agent 身份的一部分。归档时内联整个配置字典快照，读档时静态工厂方法重建。详见"层级配置管理"章节及 [`CONTEXT-configuration.md`](CONTEXT-configuration.md)。

**Role 模块（RoleModule）**：
Agent 持有的核心模块，本质是上下文贡献者 + 工具可见性贡献者 + Role 特有数据容器。字段与 `RoleDefinition` 一致（RoleId + Name + PromptText + AllowedDelegationTypes + AllowedToolNames），由 `RoleModule.CreateFrom(RoleDefinition)` 工厂方法生成。Agent 不从 agent 级注册表查询 Role。可切换--Role 切换时更换内部数据（role 管理器模式），实例稳定（区别于其他核心模块的构造时绑定）。附 `RoleSwitchSystem` 编排 Role 切换（查找 RoleDefinition → ApplyRole 换数据 → ConfigSystem.Remerge）。Role 模块同时是上下文贡献者（贡献角色提示词消息）+ 工具可见性贡献者（贡献 `AllowedToolNames` 作基线可见白名单，Agent 构造时经 `RegisterVisibilityContributor` 注册）。Agent 不感知有哪些 Role--Role 定义（`RoleDefinition`）由框架全局注册表维护，委托定义通过 `BoundRoleId` 引用 Role。

**指令模块（InstructionModule）**：
核心模块，持有回复格式+行为规则提示词文本。是上下文贡献者（贡献指令提示词消息到 instruction section）。条件贡献（ADR 0030 修订"角色无关"）：基础指令始终注入（AuthorRole.System，可外部编辑）+ 委托协议（Role 有委托能力时）+ 询问协议（被委托者时）+ 解答提示词（AnswererRole 时）。注入内容由指令注入模式控制（ADR 0038：None/Full/GrillSubset，见 `grill/临时agent指令遵循强化/CONTEXT.md`）。实现 IExternallyEditable（外部编辑仅影响基础指令文本，不影响条件注入协议文本）。Agent 构造函数自动注册为上下文贡献者。

**上下文管理模块（ContextManagerModule）**：
作为上下文贡献者注册表，维护贡献者模块列表，编排上下文构建管线。是上下文贡献者的唯一注册表和唯一出口。详见 [`Context/CONTEXT.md`](Context/CONTEXT.md)。

**Agent 流程模块（AgentFlowModule）**：
管理 agent 的核心流程进程，持有流程信号 Channel。采用事件驱动流程 + 阻塞默认执行（ADR 0026，取代 ADR 0024 非阻塞 + 等待层表）。详见 [`Systems/CONTEXT.md`](Systems/CONTEXT.md)。
_Avoid_: AgentLoopModule（旧名，已废弃）、循环模块（loop module，"循环"一词不再用于表达 agent 核心流程，统一用"流程"）

**对话历史模块（ConversationModule）**：
核心模块，持有对话历史数据。详见 [`Context/CONTEXT.md`](Context/CONTEXT.md)。

## 框架模块清单

**~~KernelModule~~（已废弃）**：
~~封装 SK Kernel 实例 + 插件注册数据。~~ 已废弃 SK 依赖（ADR 0013）。工具调用体系 grill 中决定：KernelModule 完全删除，不再作为框架模块。所有工具职责全部归 ToolRegistryModule。详见 ADR 0014。

**AiServiceModule**：
封装 AiServiceManager + 优先级规则 + 请求选项。提供 AI 服务调用基础设施。agent 直接引用。详见 [`AiService/CONTEXT.md`](AiService/CONTEXT.md)。

**ToolRegistryModule**：
工具注册表（存储框架级全局静态工具，经 `LoadFrameworkTools()` 从 [框架全局注册表](#框架全局注册表framework-toolregistry) 全量拉取）+ 工具提供者列表管理（`IToolProvider`，维护 `McpConnectionModule`/`DynamicToolModule` 等 provider）+ 工具可见性贡献者注册表 + 工具执行宿主。实现 `IToolProvider` 接口。agent 直接引用。详见 [`Tools/CONTEXT.md`](Tools/CONTEXT.md)。

**~~RoleRegistryModule~~（已废弃）**：
~~Role 定义注册表。Role 条目模块注册到此模块内部。agent 直接引用以查询可用 Role。~~ 已废弃（委托 grill 2026-07-03）：Role 定义是框架级纯静态数据，由框架全局注册表维护，不属于 agent 级。从 `AgentOptions` 移除。

**DelegationHandlerModule**：
父 Agent 侧框架模块，委托后端管理容器 + 工厂入口。作为必填框架模块加入 `AgentOptions`，不再附执行 System（执行逻辑下沉到后端专属 System）。持后端模块字典映射（`DelegationId→BackendModule`、`ChildAgentId→BackendModule`、`ChildArchiveId→BackendModule`）--委托句柄映射已移交[句柄管理器](../Handles/CONTEXT.md)（按 DelegationId 查句柄经管理器完成）。`SubmitDelegation` 工具经 `context.Agent.DelegationHandler.CreateBackend` 发起委托并获取句柄。**嵌套委托**不经此模块管理（由发起后端自管）。无委托能力的 Agent 也持有该模块--委托能力是否启用由 Role 的 `AllowedDelegationTypes` 决定。详见 ADR 0032 及 [`CONTEXT-delegation.md`](CONTEXT-delegation.md)。

**归档模块（ArchiveModule）**：
框架模块，agent 级归档/读档/唤醒入口。持 `ArchiveSystem`，承载存档/读档/递归归档/唤醒的业务逻辑。作为必填框架模块加入 `AgentOptions`。实现 `IArchiveSerializable`（继承自 `ModuleBase`）。**归档不包含销毁**--`ArchiveSystem.Archive()` 只存档 + 标记归档原因，销毁由调用方（委托后端 / 宿主程序）在归档后执行 `Agent.Destroy()`。读档时协调模块重建 + 运行时对象重建 + Agent 重建。唤醒时读档重建 + 注入新委托内容（replace/inject）。Agent 必填模块为 11 个（6 核心 + 5 框架：`AiServiceModule` + `ToolRegistryModule` + `DelegationHandlerModule` + `ArchiveModule` + `HandleManagerModule`）。详见 [`CONTEXT-archive.md`](CONTEXT-archive.md) 与 [`Handles/CONTEXT.md`](Handles/CONTEXT.md)。

**句柄管理器模块（HandleManagerModule）**：
框架模块，agent 内全部句柄（tool + agent + 临时 agent）的统一注册地。作为必填框架模块加入 `AgentOptions`，Agent 持强类型属性 `HandleManager`。持有 [句柄管理器](../Handles/CONTEXT.md)（运行时句柄容器 + 归档元数据载体）。注册顺序：HandleManager 先于 ToolRegistry（`…→AiService → HandleManager → ToolRegistry →…`），CreateSystems 时向 ToolRegistryModule 注入管理器引用。详见 [`Handles/CONTEXT.md`](Handles/CONTEXT.md)。

## 框架级定义

**Role 定义（RoleDefinition）**：
框架级纯静态数据，描述一个 Role 的完整身份：RoleId + 名称 + 提示词文本 + 工具白名单（AllowedToolNames）+ 委托白名单（AllowedDelegationTypes）+ [所需模态接口](AiService/CONTEXT.md)（RequiredModalities）。每个内置 Role 是一个 sealed 子类。由框架全局注册表维护，Agent 不直接感知。提供 `RoleModule.CreateFrom(RoleDefinition)` 工厂方法生成 `RoleModule` 实例。委托发起时由框架按后端定义（`SubAgentBackendDefinition.BoundRoleId`）查找 Role 并调用工厂方法构造子 Agent 的 `RoleModule`。
_Avoid_: Role 模板、Role 配置

**所需模态接口（RequiredModalities）**：
[角色定义](#role-定义roledefinition) 上的属性，声明该 Role 可能使用的 [模态接口](AiService/CONTEXT.md) 集合（如 `{ typeof(IVisionCapable) }`）。[AI 服务管理器](AiService/CONTEXT.md) 的服务选择据此过滤：有 [模态注册表](AiService/CONTEXT.md) 时按注册表中的模态类型过滤，无注册表时按 Role 声明过滤（确保缓存命中一致性）。不满足模态要求的服务直接排除，不参与 [关键词路由](AiService/CONTEXT.md) 候选。空集合表示纯文本 Role。

**委托定义（DelegationDefinition）**：
框架级纯静态数据，描述一个可委托的责任边界：TypeId + 名称 + 描述 + 委托分类（交付型/操作型）+ [委托表单](#委托表单)（`FormType`，POCO `Type`）或委托 JSON Schema 字符串（外部扩展用，二选一）+ 汇报定义引用列表（`ReportDefinitionIds[]`）+ 后端定义引用（`BackendDefinitionId`）+ 后端配置（`BackendConfig`，virtual 默认 null）+ 可选工作流程提示词（`WorkflowPrompt`）。每个内置委托类型是一个 sealed 子类（暴露 `FormType`）。Agent 通过委托发现工具间接感知委托类型。Role 选择由委托定义引用的后端定义决定（非直接在委托定义中指定）。委托 JSON 的解析能力归后端 System（按需 `JsonSerializer.Deserialize`），委托类型只提供 `FormType` 不负责解析。详见 ADR 0032 及 [`CONTEXT-delegation.md`](CONTEXT-delegation.md)。
_Avoid_: 委托模板、委托配置

**后端定义（BackendDefinition）**：
框架级纯静态数据，描述一个委托后端类型：TypeId + 名称 + 描述 + 工厂方法 `CreateBackendModule`。与 `DelegationDefinition`/`RoleDefinition`/`ReportDefinition` 并列。每个内置后端类型是一个 sealed 子类（如 `SubAgentBackendDefinition` 持 `BoundRoleId`/`OnChildAgentCreated`/`DelegationConfigs`，`GrillBackendDefinition` TypeId="GrillBackend"）。`BackendDefinitionRegistry` 静态类维护，框架初始化时预置 `SubAgentBackend`、`InternalDelegationBackend`、`GrillBackend`。

**汇报定义（ReportDefinition）**：
框架级纯静态数据，描述一个汇报类型：TypeId + 名称 + 描述 + [汇报表单](#委托表单)（`FormType`，POCO `Type`）或汇报 JSON Schema 字符串（外部扩展用，二选一）。TypeId 即分类（无显式分类字段）。框架预置通用汇报（Success/Failure/Impossible/CapabilityGap），静态构造函数自动注册（"常驻"），所有委托类型自动可用。专有汇报由委托类型专门定义，经 `DelegationDefinition.ReportDefinitionIds[]` 声明。委托必须且只能返回一个汇报（Report 组合体）。`ReportDefinitionRegistry` 静态类维护，框架初始化时自动注册通用汇报。

**委托表单（Delegation Form）**：
委托/汇报字段的类型化描述，以 POCO `Type` 形式存在于 `DelegationDefinition.FormType` / `ReportDefinition.FormType`。字段用 `[Description]` 标注描述，可空性（`Nullable<T>` / 引用类型 `?`）判定必填。表单的**首要用途**是经反射渲染为[中间态描述](#中间态描述)供 agent 阅读；解析能力归后端 System（按需反序列化），委托/汇报定义本身不负责解析。内置委托/汇报类型用 POCO 表单，外部扩展用 JSON Schema 字符串（`DelegationDefinition.JsonFormSchema` / `ReportDefinition.JsonFormSchema`），两者经适配器统一渲染为中间态。
_Avoid_: 委托 Schema（此名指旧的手写 JSON Schema 字符串机制，已被表单+中间态取代）

**中间态描述（Intermediate Schema Notation）**：
委托/汇报字段描述的紧凑渲染格式，介于严格 JSON Schema 与自由文本之间。语法：`{"字段名": ["类型", "描述*"]}`，必填字段在描述末尾加 `*`（由工具返回值内联提示解释）。第三元素扩展语义：数组=enum 值（`["enum", "描述", ["a","b"]]`），字符串=array 元素类型（`["array", "描述", "string"]`），对象=array<object> 子字段。`GetDelegationSchema` / `GetReportSchema` 工具统一输出此格式，与表单来源（POCO / JSON Schema 字符串）无关。
_Avoid_: JSON Schema（此名指标准 JSON Schema 规范，中间态是其精简变体）

**框架级注册表（Framework Registry）**：
框架全局静态注册表，持有框架级定义（`RoleDefinition`、`DelegationDefinition`、`BackendDefinition`、`ReportDefinition`）。不是 agent 级模块，不从 `AgentOptions` 注入。由宿主程序（Playground）在启动时注册预定义内容（D25），框架不自动加载（通用汇报除外--`ReportDefinitionRegistry` 静态构造函数自动注册）。工具通过静态调用直接访问。**POCO 化**（R1c）：定义类已全面改为 sealed + POCO（可写属性数据类），从 JSON 加载，不再使用 abstract + sealed 子类继承模式（委托后端不变）；引擎保留机制必需定义（通用汇报/SubAgentBackend 及业务后端/InstructionModule 协议文本），业务定义随版本承载。定义加载/资产包管理经 [`AssetManager`](Assets/CONTEXT.md) 统一操作。
_Avoid_: 注册维护模块（此名专指 agent 级的注册表模块）

## 资产与版本机制

**引擎与版本双层架构**：
Orange Ams 从"单一功能 app"重构为"引擎 + 版本"双层架构：引擎 = UI + 框架底层逻辑 + 模块运行时逻辑 + 委托后端 + 机制必需工具；版本 = 一次一个的重量级资产包（静态提示词/定义/schema/业务工具）。术语与机制详见 [`docs/引擎与版本双层架构/architecture-summary.md`](../docs/引擎与版本双层架构/architecture-summary.md) 与 [`Assets/CONTEXT.md`](Assets/CONTEXT.md)。
_Avoid_: 插件（弱化"版本 = 重量级特例资产包"语义）

## 提示词片段系统（外置化，已随引擎版本化实现落地 2026-08-05）

**提示词片段（Prompt Fragment）**：
框架内静态提示词的外部存储单元，一个语义文本块 = 一个片段。片段由 JSON 文件承载（metadata + content 一文件，一文件多正式版本），扁平目录存储，目录由提示词片段管理器维护，命名采用注册表注册名（Role 用 RoleId，委托用 TypeId，指令模块用 `Instruction.*` 语义名）。所有模块不直接持有提示词文本，而持有片段引用，build 时经管理器从外部文件加载。
_Avoid_: 上下文 `Fragment`（此名专指上下文构建管线中的文本包装单元，是片段的消费端，勿混淆）

**提示词片段管理器（Prompt Fragment Manager）**：
框架级管理器，维护全部片段元数据，连接外部 JSON 文件。提供：按片段 ID 获取当前生效文本（使用模式：首次加载缓存，显式清空才重载）、阅读模式（复用文件窗口直连外部文件）、写回与 replace 接口、草稿→定稿（版本 X3 递增）、清空缓存 API。连接失败时回退兜底片段集并记录警告，不抛异常。

**提示词片段密封类（Prompt Fragment Sealed Class）**：
定义类（`RoleDefinition`/`DelegationDefinition`/`InstructionModule`）包装的片段引用类型，内部持有片段元数据（片段 ID、版本、文件引用等），经提示词片段管理器连接到外部文件。定义类保留默认提示词文本作为兜底片段集生成种子。

**提示词片段版本（Prompt Fragment Version）**：
单片段版本号 X.X.X 三字段：X1 = 框架兼容版本（必须与框架版本相同）；X2 = 成套片段集版本（自由版本号，≤8 位，类似 GUID，标识社区套件）；X3 = 本地优化版本（首次加载一套片段时为所有片段分配 1，每次定稿递增 1）。框架自带兜底片段集默认版本号 0.1。

**提示词片段集（Prompt Fragment Set）**：
成套的提示词片段集合，以 X2 版本号标识，是社区化分享的基本单元。范围扩大项（委托/角色定义外置化）已由引擎与版本双层架构完整实现（`docs/引擎与版本双层架构/`）：片段收归版本/资产包 `prompts/` 目录随版本分发，定义类全面 POCO 化从 JSON 加载。

**反思状态（Reflection State）**：
agent 级全局参数控制提示词提供模块（RoleModule/InstructionModule/委托相关注入模块）进入的一种注入模式。反思状态下，模块注入片段时额外附带包装与元数据标注（片段 ID、版本号、文件路径、可修改性等），使 agent 感知其可访问/修改的片段范围。不提供"列出片段"工具--agent 能看到的片段（注入到上下文的）即为其可访问和修改的范围。类比 `InstructionModule.InjectionMode`（None/Full/GrillSubset）。反思模式开关经 agent 级特例覆盖（`ConfigModule.SetAgentOverride` "reflectionMode"）开启，非 role 级配置（反思者角色 2026-08-05 裁定）。

**反思者角色（ReflectorRole）**：
引擎机制必需角色（不随版本/资产包分发，经 `BuiltInDefinitions.RegisterEngineEssentialRoles` 常驻注册，版本定义 ReplaceAll 后重新注册）。提示词优化闭环的执行者：反思 agent 切到此 Role 后以反思模式运行，审视"反思对象"（原任务 Role 系统提示词最新版）与注入片段，用特制片段编辑工具修改并提交新版本。工具白名单 = 只读基础 + 片段编辑工具（`OpenPromptFragment`/`ReplaceInPromptFragment`/`RewritePromptFragment`/`CommitPromptDraft`/`FinishReflection`），不含业务/委托工具。
_Avoid_: 反思角色（泛义）

**反思工具（Reflection Tools）**：
引擎机制必需工具集（`ReflectionTools`，随 `DelegationTools`/`InternalDelegationTriggerTools` 无条件注册，Rebind 保留）。片段编辑工具为特制文件窗口式（无显式"写草稿"工具）：`OpenPromptFragment(fragmentId)` 打开即生成内存草稿（草稿 = 当前生效内容），创建片段编辑窗口模块（`PromptFragmentWindowModule`，注入草稿 + 贡献编辑工具可见性）；`ReplaceInPromptFragment`/`RewritePromptFragment` 修改草稿；`CommitPromptDraft` 定稿为新版本（草稿→正式版本链，X3 递增写盘，成功后移除窗口）。"多次编辑后提交" = 打开生成草稿 → 多次编辑 → 最后定稿。`StartReflection`（从归档生成反思 agent）与 `FinishReflection`（表达"结束优化"）经 `ReflectionRuntime` 静态回调转发宿主（工具不直接操作 agent 生命周期，遵守 Destroy 调用点限制）。

**反思对象（Reflect Subject）**：
反思 agent 读档时捕获的原任务 Role 系统提示词（**最新版**，经 `RoleDefinitionRegistry` 最新定义 + `PromptFragmentManager` 拉取，非归档静态快照）。由 `ReflectSubjectModule`（普通模块，IContextContributor）注入 system section，包装格式与其他模块反思模式一致（`<reflect-subject ...>`，经 `ReflectionWrapping` 统一 `======` 隔断），标注"反思对象（本次优化目标）"。使反思 agent 明确本次要优化的提示词片段。

**反思包装隔断（Reflection Wrapping）**：
反思模式注入包装辅助（`ReflectionWrapping.Wrap(tag, attrs, content)`），统一 `======` 首尾各一行隔断 + XML 风格标签块（`<tag attr="...">...</tag>`）。反思模式下所有工作流程类注入（RoleModule 的 `<prompt-fragment>`、ReflectSubjectModule 的 `<reflect-subject>`、SkillModule 的 `<skill>`、SkillEditModule 的 `<skill-edit>`、DelegationModule 的 `<delegation>`）统一应用，防止多个工作流程在上下文中互相冲突导致 agent 效率下降。统一 LF 行尾。

**Skill 组织形态（Skill Layout）**：
skill 在 skills 目录（workspace 级 `.ams/skills/`、用户级 `~/.ams/skills/`、内置 `bundled/skills/`，高优先级覆盖低优先级）以两种形态存在：**文件夹 skill**（推荐，文件夹名 = skill 名，入口文档 `SKILL.md`，可附带多文件资源）与**平铺 skill**（兼容旧结构，`{skillId}.md` 直接放根目录）。`SkillScanner` 先扫根目录平铺 md（skillId = 文件名），再无限递归检测各目录 `SKILL.md`（skillId = 目录相对路径，统一 `/` 分隔符，可嵌套如 `a/b`）；平铺与文件夹撞名时两者用完整相对路径（平铺保持 `git-workflow`，文件夹改为 `git-workflow/SKILL`）。agent 看到的 name/description 来自 YAML front matter 字段。`.ams/skills` 对 agent **只读放开**（OpenFileWindow/ListDirectory/SearchContent 可访问 skill 文件夹内任意文件，写入仍拦截，仅 skill 工具专用放行）；`ListSkills`/`ReadSkill` 返回 `path` 字段供定位辅助资源。

**Skill 窗口模块（Skill Module）**：
skill 的窗口化注入载体（普通模块，IContextContributor，document section 优先度 190）。打开 skill（ReadSkill / 委托预装）时创建：持 SkillId + SkillName + 注入正文（[注入缓存](../Context/CONTEXT.md)，去 front matter 后正文）。Build 注入正文到 document 区（反思模式 XML 包装 + `======` 隔断，tag="skill-window"）。实现 [外部可编辑接口](../Editing/IExternallyEditable.cs)：暴露 skillName + 缓存正文 + [缓存失效](../Context/CONTEXT.md) 标记，用户可编辑缓存内容不改 skill 原文；改原文 = 修改 skill 源 + 标记缓存失效。静态模式并入缓存：读档后源（SkillRegistry）不存在时用已归档缓存内容注入，源重新出现后由用户手动标记失效刷新（无自动复活）。
_Avoid_: skill 编辑窗口（SkillEditModule，面向反思者）

**Skill 反思（Skill Reflection）**：
反思模式下 skill 处理机制：任务执行时用过的 skill 经 `SkillModule` 归档恢复注入（带 skillId，反思模式 XML 包装 + `======` 隔断）；反思者按规则处理——**使用了 skill 则健全化优化（ReplaceInSkill/WriteSkill），未使用但需求明确且流程固定则 CreateSkill 新建**（三段结构：适用场景/工作流程步骤/注意事项，内容源自任务真实执行）。触发由委托者指令模块提示驱动（子 agent 新工作 + 固定流程 → 父 agent 自主判断发起反思，纯提示性无硬判定）。

**skill 反思工具（Skill Reflection Tools）**：
引擎机制必需工具集（`SkillReflectionTools`，随 `ReflectionTools` 无条件注册，Rebind 保留，可见性由 ReflectorRole 白名单控制）。自带写 `.ams/skills` 目录能力（专用放行，非放宽 BasicTools 受保护目录）：`CreateSkill(skillId, name, description, content)` 检查重名（已存在则拒绝，引导优化路径）→ 写入 `.ams/skills/{skillId}/SKILL.md`（文件夹形态，YAML front matter name/description + 正文；skillId 可含路径段如 `a/b`，带防穿越校验，拒绝 `..`/绝对路径/空段/非法字符）→ 打开 skill 编辑窗口注入全文；`ReplaceInSkill`/`WriteSkill` 按 skillId 盘上探测定位（平铺 `{skillId}.md` 或文件夹 `{skillId}/SKILL.md`）直写盘（补丁替换/整体重写正文保留 front matter），编辑窗口自动同步；`CloseSkillEdit` 移除窗口。

**skill 编辑窗口（SkillEdit Module）**：
反思者编辑 skill 的窗口载体（普通模块，对齐 `PromptFragmentWindowModule` 模式）：持 SkillId + 当前内容（定位 `.ams/skills` 下平铺 `.md` 或文件夹 `SKILL.md`），IContextContributor 注入（带 skillId 标注，反思模式 `======` 隔断 + XML 包装），IToolVisibilityContributor 贡献编辑工具可见性（ReplaceInSkill/WriteSkill/CloseSkillEdit）。生命周期：CreateSkill 创建 → 编辑（直写盘即时生效）→ CloseSkillEdit 移除。

**反思 agent（Reflection Agent）**：
提示词优化闭环的运行载体。从任务归档经 `ReflectionAgentFactory.Create(archiveId, store, toolSourceAgent)` 生成：读档重建（`BuildAgentFromArchive` skipRestore=true + skipRegistry=false，保留任务对话上下文，委托后端展示模式）→ **强制新 Agent.Id**（读档前替换存档 agentId，与活跃主 agent 同归档 Id 不冲突，反思 agent 不参与委托恢复无副作用）→ 捕获原 Role 最新片段注入反思对象 → 切 ReflectorRole → agent 级覆盖开启反思模式。**注册 AgentRegistry**：经 FlowMonitorSystem"未分配活跃 agent 作为根节点"逻辑自动显示在 agent 树（根节点，可选中查看对话）。**不归档**——仅从归档生成快照运行，反思者调 `FinishReflection` 或 UI 中断后由宿主直接销毁。中断路由：桥接 `Interrupt` 识别 `ReflectSubjectModule`（反思 agent 专属模块）→ 经 `ReflectionRuntime.FinishRequested` 通知宿主销毁（不依赖委托父链）。宿主（OrangeApp）持有反思 agent 字典并管理其生成/启动/销毁。

## 外部编辑与删除接口

**外部可编辑接口（IExternallyEditable）**：
内核模块向外部 UI 暴露可变字段快照的编辑接口，提供 `WriteSnapshot()`/`ApplySnapshot(reader)` 两方法（writer/reader 模式，快照含 `__type` 字段供编辑策略匹配）。与归档接口（IArchiveSerializable，重建语义）分离——编辑语义是"应用新数据"（仅可变字段快照）。实现类经 WriteSnapshot 决定暴露范围。放 `src/Editing/`。桥接层监视器经此接口取快照 → 匹配编辑策略 → 渲染编辑 UI → 应用修改写回。
_Avoid_: 编辑接口（泛称，指实现类与机制的合称）

**外部删除接口（IExternallyDeletable）**：
内核模块向外部 UI 暴露"从所属 agent 删除自身"能力的接口，提供抽象方法 `DeleteSelf()`。与外部可编辑接口平行（同放 `src/Editing/`）。"允许继承的模块类别"由 `Agent.GetDeletableModules()` 扫描过滤 + 接口文档约定约束。`ModuleBase.DeleteSelf()` 虚方法提供默认完整注销（上下文贡献者 + 工具可见性贡献者 + 容器移除），接口实现者 override 添加额外注销逻辑后再调 `base.DeleteSelf()`。
_Avoid_: 删除接口（泛称）、外部删除（泛称）

**表单化（Formalize）**：
对 JSON 数组施加[索引包装](#索引包装（Index-Packed Array）)的处理过程：为数组每个元素插入 `_index` 字段，并在外层包装对象顶层记录 `_count`。表单化静态 helper 方法一接受两个**等长** JSON 数组（全字段数组 + 可变数组），各自表单化后返回两个包装对象；方法二（[反表单化](#反表单化（Deformalize）)）按索引对齐合并回完整数组。用于数组向编辑快照暴露时"全字段结构对齐 + 仅[可变字段](#可变字段（Mutable-Field）)可编辑"的矛盾解决。由模块在 `WriteSnapshot` 内调用（模块最清楚可变字段），[反表单化](#反表单化（Deformalize）)由外部编辑逻辑调用（`ApplySnapshot` 直接接触完整结果数组）。
_Avoid_: 序列化（归档语义，重建）、封装数组（泛称）

**可变字段（Mutable Field）**：
模块经外部编辑接口声明为可编辑的字段集合。在表单化协议中，模块以仅含可变字段的数组（`xxxMutable`）与全字段数组（`xxx`）配对暴露，表单推断只渲染可变字段。
_Avoid_: 可编辑字段（泛称）

**不可变字段（Immutable Field）**：
快照中存在但不允许用户编辑的身份/时间戳等字段，随全字段数组暴露仅供结构对齐，不渲染为表单控件。反表单化时原项保留其值。
_Avoid_: 只读字段（泛称）

**索引包装（Index-Packed Array）**：
[表单化](#表单化（Formalize）)数组的承载形态——JsonObject `{ "_count": N, "_items": [ { "_index": i, ... }, ... ] }`。`_count` = 索引数（数组长度），`_items` = 带 `_index` 的元素列表。表单推断逻辑以此识别"已表单化数组"（无 `_count`/`_index` 视为未表单化，直接报错），元素按 `_index` 对齐。
_Avoid_: 包装数组（泛称）、索引数组

**反表单化（Deformalize）**：
表单化 helper 方法二——输入带[索引包装](#索引包装（Index-Packed Array）)的原始数组 + 修改过的可变数组，按 `_index` 对齐合并：原数组项保留不可变字段、以可变项字段覆盖可变字段；可变数组新增索引 → 新增项（仅可变字段）；原数组有而可变数组缺失的索引 → 删除该原项。输出新的完整数组（去索引包装）。
_Avoid_: 合并数组（泛称）、解包装

## 模块化工具结果

**模块化工具结果（Modular Tool Result）**：
工具执行模式：`ToolResult` 只返回操作状态（成功/失败），实际内容通过工具创建或更新的普通模块（`IContextContributor`）注入上下文。模块的 `Build()` 方法将内容贡献到上下文构建管线。与直接在 `ToolResult` 中返回文本内容的工具相对。**适用范围**：创建/更新模块型工具采用此模式--`FileWindowModule`（`OpenFileWindow` 创建模块）、`ImageContextModule`/`AudioContextModule`（`LoadImage`/`LoadAudio` 创建模块，额外实现 `IExtendedModalityContributor` 贡献模态数据）、`SubmitDelegation`（创建 `DelegationBackendModule`）、`SubmitReport`（写入 `DelegationBackendModule`）。查询型工具（`ListDelegations`/`GetDelegationSchema`）不创建模块，直接返回 JSON 内容，不采用此模式。
_Avoid_: 内容注入模式、结果旁路

## 全局 Agent 注册表与销毁

**全局 Agent 注册表（AgentRegistry）**：
框架级全局静态注册表，`ConcurrentDictionary<Guid, Agent>`。Agent 创建时赋予 GUID 并注册，`Destroy()` 时注销。解决多 Agent 通讯的父子定位。注册表只存 `Guid → Agent` 映射，父子关系由 `DelegationModule`（子持父 `ParentDelegationHandler` 引用）+ `DelegationBackendModule`（父持 `ChildAgentId`）维护。子→父通讯：`SubmitReport` 经 `DelegationModule.ParentDelegationHandler.FindByChildAgentId` 写父侧 `DelegationBackendModule`。
_Avoid_: Agent 管理器、Agent 容器（此名专指单个 Agent 的模块容器）

**Agent 标识（Agent Id）**：
Agent 创建时赋予的 `Guid`，`Agent.Id` 只读属性。读档时通过 `Agent` 构造函数重载注入存档时的 Agent.Id（绕过 `AgentBuilder.Create` 的新 GUID 生成），保留存档身份。存档 ID（ArchiveId）= AgentID + 版本号，与 Agent.Id 不同--存档 ID 用于存档数据定位，Agent.Id 用于 AgentRegistry 活跃 agent 查找。

**模块实例标识（Module Instance Id）**：
模块实例的全局唯一标识，格式 `{agentId:N}/{ModuleTypeId}/{guid前8位}`--由所属 Agent.Id + 模块类型标识（`ModuleTypeId`，= `GetType().Name`）+ 随机 GUID 前 8 位组成。同一 Agent 内同类型多实例（如多个 `DelegationBackendModule`）借此区分。注册到 Agent 后方可访问（需 `Owner.Id`），首次访问惰性生成。存档/读档时由 `ModuleBase` 基类 `Serialize`/`Deserialize` 自动保留（归档键 `__instanceId`），读档时从存档恢复而非重生成，确保跨会话稳定。与 `ModuleTypeId`（类型级）和 `Agent.Id`（agent 级）正交。
_Avoid_: 模块 ID（歧义）、模块类型 ID（此名专指 `ModuleTypeId`，类型级标识非实例级）

**Agent 销毁（Agent Destroy）**：
`Agent.Destroy()` 完全销毁 Agent 及其模块，不可逆。执行五步：(1) 置 `_isDestroyed`（幂等）；(2) **递归销毁在内存子 agent（活跃态+空闲态）**--遍历 `SubAgentBackendModule`（精确类型匹配，因仅此后端持 `ChildAgentId` 创建独立子 agent 实例；`InternalDelegationBackendModule` 是同 agent 内 Role 切换无独立子 agent，不参与递归销毁）查 `AgentRegistry`，对仍存在的子 agent（无论活跃或空闲态）调 `Destroy()`（递归，孙 agent 一并销毁）；(3) 遍历所有模块调 `OnDestroy()`；(4) 清空模块容器 `_modules`/`_modulesByType` + 强类型属性置 null；(5) 从 `AgentRegistry` 注销。`ModuleBase.OnDestroy()` 虚方法（默认空），子类按需覆写释放自有资源--`AgentFlowModule.OnDestroy` 关闭 Channel + Dispose BroadcastBlock；`DelegationModule.OnDestroy` Dispose `LinkedCts`。销毁后核心入口抛 `ObjectDisposedException`。**销毁调用点限制**：内核中 `Agent.Destroy()` 的调用点只允许出现在委托后端和桥接层代码中，其他内核模块（含 `ArchiveSystem`）不调用销毁。子 Agent 在委托后端 `ExecuteAsync` 完成后归档（archiveReason=完成汇报），归档后保持空闲态在内存（不自动销毁）；运行时中断归档的子 Agent 由 `ArchiveSystem.Archive` 经 agent-委托归档链递归归档；顶层 Agent 归档由宿主程序触发。**显式销毁场景**：委托后端显式销毁（如委托完成且无需保留空闲态）/ 桥接层显式销毁（宿主关闭、UI 用户触发销毁空闲态 agent 释放内存）。**递归销毁语义**：`Destroy()` 递归销毁在内存子 agent（活跃+空闲态，级联清理），避免孤儿空闲态 agent 永驻内存；委托后端的 `RestoreAsync` 通过 `IsDestroyed` 守卫跳过已销毁子 agent 的归档。

_Avoid_: Dispose（语义偏弱，暗示可重建）、Terminate

## 迁移策略

**新命名空间**：
新架构代码使用 `Orange.Ams` 命名空间（Agent-Module-System 缩写），位于 `Ams/src/` 目录下。旧代码保持原命名空间和位置不变。

**渐进式独立项目迁移**：
AMS 是独立项目（`Orange.Ams.csproj`），不引用 SK，不引用 OrangeAgent（ADR 0013）。旧代码（`Orange.csproj`）保留 SK 依赖不动。先搭建新架构骨架（agent、模块基类、机制基类、上下文构建管线），然后逐个迁移业务模块。新功能用新架构，旧功能逐步迁移。旧代码在对应功能迁移完成后删除。迁移期间允许旧代码引用 AMS（单向依赖），AMS 不反向引用旧代码。
