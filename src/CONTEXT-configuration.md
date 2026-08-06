# App 层封装与层级配置管理术语表

AMS 架构中 App 应用层封装和四层层级配置管理系统的术语定义。涵盖 OrangeApp 类、内核/app 代码边界、ConfigBase 基类、四层覆盖、ConfigSystem 等。

## App 层封装（ADR 0029）

**App 层（Orange.Ams.App）**：
内核库之上的应用层封装项目，依赖 `Orange.Ams`。封装"内核 + 桥接层具体实现 + 环境逻辑"为框架运行时具象化入口 `OrangeApp`。内核保持纯净（不含 app/环境逻辑），可被任何宿主引用。未来基于内核开发其他应用时，依赖 `Orange.Ams` 不依赖 `Orange.Ams.App`。
_Avoid_: 应用入口类（此名专指选项 A 的轻量封装，已被否决）

**OrangeApp 类**：
框架运行时具象化入口。`new OrangeApp()` 生成实例，`Initialize()` 初始化框架资源（加载框架级配置 + AI 服务管理器 + archive store）。app 持桥接模块（默认命令行桥接，宿主可替换）。app 与主 Agent 1:1，但主 Agent 非构造时绑定--app 有"未绑定主 Agent"初始状态，由用户选择 `CreateMainAgent()`（新建，从框架级配置派生任务级）或 `LoadMainAgent(archiveId)`（读档，从归档恢复任务级 + agent 状态）。
_Avoid_: 应用构建器（builder，语义偏轻，不体现"运行时具象化"）

**App 宿主无关性**：
app 不含输入循环（输入循环归宿主）。app 持桥接（框架运行时协议层），宿主通过 app 暴露的桥接 API 提交输入/等待空闲。app 不绑定具体 UI 交互模式，但持桥接抽象 + 默认命令行实现。

**内核/app 代码边界**：
- 留内核：Agent/Module/System 核心、工具体系、AI 服务、流程、委托、归档、桥接抽象（`BridgeModuleBase`/`IOutputRenderer`/`FlowEvent*`）、全局配置管理器、`ConfigBase` 基类、`ConfigSystem`、`TaskConfigModule`。
- 移 app：桥接具体实现（`BridgeModule`/`ConsoleOutputRenderer`/`BridgeSystem`）、`OrangeApp` 类、环境逻辑（workspace 定位/ai-services 查找/配置文件 I/O）、框架级配置子类。

## 层级配置管理（ADR 0029）

**配置形态**：
强类型配置类为运行时权威源，配置文件为唯一修改源。配置类自负责文件 I/O（加载/reload/生成默认模板）。无运行时修改方法（只能改文件 + reload 读取）。

**ConfigBase（配置类基类）**：
配置类抽象基类，持配置黑板字典（`Dictionary<string, object>` 通用存储）+ JSON reader/writer I/O（复用框架 `ArchiveReader`/`ArchiveWriter`）。子类加强类型字段（转发到黑板字典）。框架/主 agent 配置用子类（强类型），一般模块配置用基类 + 类型声明 + 自行 override read/write。**全局配置管理器（内核）提供配置管理模型（基类 + 合并机制），app 实现具体的配置类型（框架级配置子类）**。
_Avoid_: 配置对象（config object，泛指）、配置项（config item，指单个配置字段）

**配置层级（覆盖优先级从宽到窄）**：
四层层级覆盖配置系统：
- **框架级**：全局配置管理器（项目级静态类，从文件加载），按 `ModuleTypeId` 分节。唯一文件源。所有 agent 共享默认。
- **任务级**：`TaskConfigModule`（普通模块，按需注册），向上搜索 agent 树。主 agent 注册作为任务级源头，子 agent 通常不注册向上搜索找到主的。子 agent 也可注册覆盖父链任务级配置。
- **Role/委托定义级**：`RoleDefinition`/`DelegationDefinition` 内联 `ConfigBase` 字段，定义该 Role/委托类型的配置覆盖。
- **单 agent 级**：`ConfigModule` 自持 agent 级特例（最高优先级覆盖）。
_Avoid_: 配置级别（config level，歧义）

**全局配置管理器（Global Config Manager）**：
项目级静态类（独立于 app，类似 `AgentRegistry`/`RoleDefinitionRegistry`），只存框架级配置。从配置文件加载，按 `ModuleTypeId` 分节。提供 `Get(moduleTypeId)`/`Reload()`/`GenerateTemplate(path)` API。不维护快照持久化状态--快照是合并结果，由调用方持有/内联。app 构造依赖配置类，故配置管理器不能归 app（循环依赖）。
_Avoid_: 配置服务（config service）、配置中心（config center）

**TaskConfigModule（任务配置模块）**：
普通模块（非核心模块），持任务级配置（按 `ModuleTypeId` 分节的 `Dictionary<string, ConfigBase>`）。任何 agent 可按需注册。合并时 `ConfigSystem` 向上搜索 agent 树：本 agent `GetModule<TaskConfigModule>()` → 无则经 `DelegationModule.ParentAgentId` + `AgentRegistry` 找父 agent → 递归到根（无 `DelegationModule` 的 agent 即为根/主 agent）。不区分主/子 agent 类型，用 agent 树自然结构解决配置继承。
_Avoid_: 任务模块（task module，歧义）

**ConfigSystem（配置机制）**：
附着于 `ConfigModule` 的 System，负责合并四层配置填充 `ConfigModule` 字典。合并延迟到 Agent 构造末尾（所有模块注册后触发首次合并）--`ConfigModule` 保持第一个注册（配置入口），但 `ConfigSystem` 首次合并在所有模块注册后。reload 为显式调用（`app.ReloadConfig()` → 全局配置管理器 `Reload()` + 遍历活跃 agent `ConfigSystem.Reload()`），重新合并全部四层（内联层不变，等价于刷新框架级部分）。

**配置拉取模式（拉模式）**：
`ConfigSystem` 从全局配置管理器全量拉取框架级配置，按层级合并，填充 `ConfigModule` 字典。模块按需读（`Owner.Config.Get<T>(instanceId)`），不主动声明配置。配置文件是权威源--文件里定义的配置节就是全部配置，模块不声明配置项。

**配置归档/读档**：
配置快照内联到归档--`ConfigModule` 序列化整个配置字典到存档。读档时静态工厂方法从内联数据重建配置快照传回 `ConfigModule`。全局配置管理器不参与读档（不维护快照持久化状态）。
