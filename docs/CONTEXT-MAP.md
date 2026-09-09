# Orange.Ams 上下文地图

本目录包含 Orange 框架重构项目（Agent-Module-System 架构）的全部文档。与原项目文档独立。

## 上下文索引

AMS 采用模块化 CONTEXT 结构，每个领域 CONTEXT 文件与对应代码同级，是纯术语表（glossary）。

| 上下文 | 位置 | 核心关注 |
|--------|------|----------|
| 核心架构 | `src/CONTEXT.md` | Agent/Module/System 三层定义、模块五层分类、注册表模式、System 设计、Agent 模块容器、核心/框架模块清单、框架级定义、模块化工具结果、全局 Agent 注册表与销毁、迁移策略 |
| 上下文构建管线 | `src/Context/CONTEXT.md` | 操作容器/上下文容器/容器条目、贡献者机制、构建优先度、片段消息密封、对话历史数据模型（ConversationRecord/ParseResultEntry/UserInputEntry/上下文注入条目）、协议折叠 |
| 工具体系 | `src/Tools/CONTEXT.md` | 工具注册表、可见性贡献、ToolFunction/schema、ToolCallHandle/ToolResult/ToolCallContext、执行流程、等待机制（layer + 等待工具 + 等待层表）、工具超时、特性标注反射、三段式错误处理 |
| 句柄模型 | `src/Handles/CONTEXT.md` | 句柄、句柄管理器、句柄树、句柄状态、ct 包装、句柄停止语义、句柄读档接口（去中心化递归读档），统一 tool/agent 异步执行表达 |
| 内核句柄机制（对外） | `docs/内核句柄机制.md` | 供外部 UI 消费的内核句柄机制：对外 API 面（HandleManager/Handle/子类）、句柄树快照 DTO、HandleState 语义、控制操作合法表、生命周期注册、UI 消费约定、已知边界 |
| AI 服务机制 | `src/AiService/CONTEXT.md` | AiService/IAiServiceClient/AiServiceManager 三层、两阶段反序列化、ApiRequestSystem/AiServiceSelectionSystem、优先级规则、硬错误降级、重试分层、AiResponse/AiUsage |
| 核心流程 | `src/Systems/CONTEXT.md` | 事件驱动流程、FlowSignal 体系（ToolUpdateSignal）、RunFlowSystem、控制权交换（等待层表驱动）、流程步骤、DebugSystem、FlowEvent 体系、DataFlow 广播 |
| 委托与交互体系 | `src/CONTEXT-delegation.md` | 委托后端体系（BackendModule/Handle/Report）、委托工具集（DelegationTools）、询问-解答协议、内部委托后端、通用 Role 可见性、Role 切换、临时 Agent、MRA 死代码标注、多阶段委托后端（阶段转换声明/共享可见性/计划文档）、循环项目规划者（LPP）骨架、分级委托体系、代码搜索者/代码分析者分工 |
| 存档/读档/归档/唤醒 | `src/CONTEXT-archive.md` | 序列化/反序列化、存档/读档/归档/唤醒、Agent 三状态、读档模式（激活/查看）、孤儿 agent、归档原因、读档恢复（经句柄读档接口去中心化递归，ADR 0040）、阻塞执行表、存档 ID、存档方向与顺序 |
| Grill 模式与任务知识库 | `src/CONTEXT-grill.md` | Grill 模式、CONTEXT 文件体系（项目级/扁平化）、CONTEXT 包装工具、双轨写入制、对齐/实现阶段、委托绑定 ID、文档同一性、DocManagerModule（替代 TKB Store/KBConnectorModule）、注入与可见性 |
| App 层封装与层级配置管理 | `src/CONTEXT-configuration.md` | OrangeApp 类、内核/app 代码边界、ConfigBase 基类、四层层级覆盖配置、TaskConfigModule、ConfigSystem、配置拉取模式、归档/读档适配 |
| 架构决策记录 | `docs/adr/` | 重构架构的关键决策记录，从 0001 开始独立编号（40 个 ADR） |
| 工具开发规范 | `docs/TOOL-DEVELOPMENT-GUIDE.md` | 框架内工具开发与拓展规范：特性标注、CSDelegate、参数类型、注册、可见性、执行上下文、错误处理 |
| 工具调用实现计划 | `docs/TOOL-CALL-IMPLEMENTATION-PLAN.md` | 工具调用原生适配的实现计划（已完成，含 Grill 断点修订） |
| AI 服务实现计划 | `docs/AI-SERVICE-IMPLEMENTATION-PLAN.md` | AI 服务机制的实现计划（含详细伪代码）：三层架构、双路径、硬错误降级、DeepSeek client |
| 流程系统实现计划 | `docs/FLOW-SYSTEM-IMPLEMENTATION-PLAN.md` | Agent 核心流程 System 的实现计划 |
| 端到端运行实现计划 | `docs/END-TO-END-IMPLEMENTATION-PLAN.md` | 端到端运行实现计划：提示词模块填充、Agent 自动注册贡献者、DebugSystem 扩展、Playground 项目 |
| 外部交互桥接机制设计计划 | `docs/INTERACTION-SYSTEM-DESIGN-PLAN.md` | 外部交互 System 设计计划：流程状态感知、输出推送、DebugSystem 拆分、Playground 简化（含 10 个待对齐决策点） |
| 多模态输入支持 | `src/Context/CONTEXT.md`（拓展输入模态章节）+ `src/AiService/CONTEXT.md`（模态接口章节） | 拓展模态管理器接口、拓展模态条目、占位 message、模态接口（IVisionCapable/IAudioCapable）、模态能力、模态注册表 |
| 多模态实现计划 | `docs/multimodal/实现.md` | 多模态输入支持实现执行依据：6 阶段（类型接口->数据模型->上下文构建->服务选择->模态模块工具->集成测试），类/方法级伪代码，测试与验收标准。实现以此文件为准 |
| 多模态 Tool 开发指南 | `docs/multimodal/多模态Tool开发指南.md` | 新增模态类型的完整开发流程：模态接口定义、模态上下文模块（三接口实现）、模态工具（四处注册/注销模式）、Phase 1/2 上下文构建、归档持久化、测试编写。含完整视频模态示例 |
| 多模态 AI 服务配置指南 | `docs/multimodal/多模态AI服务配置指南.md` | 模态接口实现（IVisionCapable/IAudioCapable）、GUID 匹配替换占位 message、服务配置文件格式、服务选择模态过滤机制、ApplyModalityContent 请求管线。含完整 OpenAI 兼容视觉服务示例 + 排错指南 |
| BasicToolService 移植计划 | `docs/BASIC-TOOLS-MIGRATION-PLAN.md` | 旧项目 BasicToolService 12 个基础工具移植到 AMS：静态类 BasicTools、FileWindowModule、动态模块注册注销、分阶段伪代码与测试验收（含 Grill 修订记录 G1-G4） |
| BasicTools 实现计划（Grill 对齐版） | `docs/BASIC-TOOLS-IMPLEMENTATION-PLAN.md` | grill 对齐后的详细实现执行依据：阶段 0 框架扩展 + 阶段 1-3 类/方法级伪代码 + 测试 + 验收。实现以此文件为准 |
| 委托机制迁移计划 | `docs/DELEGATION-MIGRATION-PLAN.md` | 多 Agent 委托-汇报机制迁移到 AMS：框架级定义注册表、DelegationHandler 中间层、Agent 间通讯、模块化工具结果、分阶段实现（全部 6 阶段 grill 已完成，25 个架构决策 D1-D25，进入实现阶段） |
| 委托机制实现计划（Grill 对齐版） | `docs/DELEGATION-IMPLEMENTATION-PLAN.md` | grill 对齐后的阶段 3-6 一次性实现执行依据：基础设施（AgentRegistry/Destroy/ReportModule）+ 工具层（DelegationTools 4 工具）+ 上下文贡献（goal/delegation/instruction）+ 内置定义（6 委托类型+6 Role）+ 测试验收。实现以此文件为准 |
| ADR 0024 实现计划 | `docs/ADR-0024-IMPLEMENTATION-PLAN.md` | 非阻塞工具执行与等待层表机制的详细实现执行依据：10 阶段（数据模型→等待层表→超时→注册表→执行→解析→流程→等待工具→委托→测试），类/方法级伪代码，测试与验收标准。实现以此文件为准 |
| App 层封装与配置管理实现计划 | `docs/APP-CONFIG-IMPLEMENTATION-PLAN.md` | ADR 0029 实现执行依据：10 阶段（ConfigBase 基类→全局配置管理器→ConfigModule 改造+ConfigSystem→TaskConfigModule→Role/委托定义内联→归档/读档适配→子 Agent 合并适配→Orange.Ams.App 项目+OrangeApp→Playground 改造→测试验收），类/方法级伪代码，测试与验收标准。实现以此文件为准 |
| 桥接层机制 | `src/Bridges/CONTEXT.md` | 桥接模块（第四类模块）、桥接 System、DataFlow 订阅、IOutputRenderer、命令行桥接实现 |
| Avalonia UI 桥接层 | `docs/adr/0033-avalonia-ui-bridge.md` | Avalonia 12.1.0 桌面宿主、桥接三件套（AvaloniaBridgeModule/System）、三栏 UI 信息架构、外部修改接口、编辑策略框架、10 个实现断点 |
| 评测基础设施（AMS） | `benchmarks/Orange.Ams.Benchmarks/CONTEXT.md` | GAIA 基准测试：Benchmark/Benchmark Task/Examinee Role/ExamAnswerModule/Task Workspace/Scorer/Submission/委托链/Skipped Task，每条标注与 AMS 核心术语的映射差异 |
| 未来功能指引 | `docs/future-guidance.md` | 从旧文档提取的无技术依赖业务决策：委托-汇报、Role体系、内部委托、压缩、工具、提示词、经验机制等 |
| 重构变更记录 | `docs/refactoring-changes.md` | 旧架构→AMS重构中所有与当前设计冲突的变更点：旧设计→新设计+理由 |
| 技术依赖待评估 | `docs/tech-dependencies-pending.md` | 旧文档中有技术依赖、AMS未涉及但未来可能利用的机制设计，指向旧文档具体位置 |
| 测试项目规划者 | `docs/测试项目规划者/需求.md` + `docs/测试项目规划者/实现.md` | 测试项目规划者--三阶段（分析->构建->验证）专注项目测试构建的多阶段委托后端。Stage 1 代码分析产出测试要点，Stage 2 委托 CodeImplementation 构建测试套件，Stage 3 运行测试+问题三分类+Stage 2/3 循环回退。术语见 `src/CONTEXT-delegation.md` 测试项目规划者章节 |
| 资产与版本管理 | `src/Assets/CONTEXT.md` | 资产管理器（静态/运行时双注册表）、资产版本 X.Y、子资产版本 X.Y.Z、资产包注册表、三级错误处理、hook 脚本接入点、提示词片段/管理器/版本、严格资产模式、内置版本、入口 Role、工具绑定 |
| 引擎与版本双层架构 | `docs/引擎与版本双层架构/` | 需求（R0-R4）/实现计划（implementation.md + implementation-grill-plan.md）/7 部分详细计划（part1-data-model ~ part7-code-review）+ 架构总览（architecture-summary.md）+ review 报告（review-report.md）。引擎/版本双层架构：版本 = 一次一个重量级资产包；资产包 = 插件语义可热插拔。**全部完成（2026-08-05）**：部分 1-6 实现并验收 + P7 代码 review（2 Blocker/14 Major/16 Minor/15 Nit 全部修复）|
| 提示词外接化 + 片段管理器 | `docs/提示词外接化/提示词外接化-需求.md` + `-需求-grill计划.md` + `-grill交接.md` | 静态提示词（WorkflowPrompt/InstructionModule/RoleDefinition.PromptText）外置化为外部 JSON，框架级提示词片段管理器统一连接（缓存/版本 X.X.X/写回/反思状态注入）。需求 Q1-Q13 已对齐；范围扩大至委托/角色定义外置化（Q14-Q17）已由引擎与版本双层架构完整实现（片段收归版本/资产包 prompts/ 随版本分发）。术语见 `src/CONTEXT.md` 提示词片段系统章节 |

## 上下文间关系

```
核心架构 ←── 上下文构建管线（模块三层分类 + 贡献者机制基础）
         ←── 工具体系（注册表模式 + System 附着）
         ←── AI 服务机制（框架模块 + System 附着）
         ←── 核心流程（AgentFlowModule + RunFlowSystem 编排所有步骤）
         ←── 委托与交互体系（框架级定义、DelegationHandlerModule、委托后端模块分类）
         ←── 存档/读档/归档/唤醒（Agent 生命周期、AgentRegistry、ArchiveModule）
         ←── App 层封装与层级配置管理（ConfigModule 定义、内核/app 边界）

上下文构建管线 ←── 核心流程（ContextBuildSystem 是流程步骤 1）
                ←── 工具体系（ContextAdapter 拉取可见工具集）
                ←── AI 服务机制（ContextAdapter 取 RequestOptions 组装 AiRequest）

工具体系 ←── 核心流程（ReplyParseSystem 触发 ToolExecutionSystem，LayerCompleteSignal 投递）
         ←── 上下文构建管线（ConversationRecord 子类注入容器，sealed Message + Tags）
         ←── 委托与交互体系（DelegationTools 注册到 ToolRegistryModule）

AI 服务机制 ←── 核心流程（ApiRequestSystem 是流程步骤 2-3，AiServiceSelectionSystem 构造 AiRequestContext）

委托与交互体系 ←── 核心架构（DelegationHandlerModule 框架模块、委托后端模块分类）
                ←── 存档/读档/归档/唤醒（委托归档链、唤醒 ReactivateAsync、句柄重建）
                ←── 核心流程（SubmitDelegation 阻塞等待、委托 layer 计数）

存档/读档/归档/唤醒 ←── 核心架构（ArchiveModule 框架模块、Agent.Destroy）
                     ←── 委托与交互体系（agent-委托归档链、DelegationBackendModule 归档）
                     ←── 句柄模型（读档经句柄读档接口 `AgentHandle.Restore()` 去中心化递归，ADR 0040）

Grill 模式与任务知识库 ←── 委托与交互体系（GrillBackendModule、GrillDelegationModule）
                       ←── 核心架构（DocManagerModule 普通模块，2026-07-27 替代 KBConnectorModule/TKB Store）
                       ←── 存档/读档/归档/唤醒（需求/实现文档文件系统管理，与归档解耦）

App 层封装与层级配置管理 ←── 核心架构（ConfigModule、ConfigSystem 附着）
                         ←── 存档/读档/归档/唤醒（配置快照内联归档）
                         ←── Grill 模式与任务知识库（TaskConfigModule.EnableGrillMode）

Avalonia UI 桥接层 ←── 桥接层机制（AvaloniaBridgeModule 继承 BridgeModuleBase，复刻事件循环逻辑）
               ←── 核心流程（订阅 AgentFlowModule.EventBlock → BroadcastBlock → FlowEvent 体系）
               ←── 核心架构（AgentRegistry 生命周期事件 → 多 agent 聚合）
               ←── App 层封装（OrangeApp 桥接工厂注入 → Avalonia 桥接）
```

## 当前实现断点

### 已完成

- **架构骨架**（ADR 0001-0012）：Agent/Module/System 三层、模块三层分类、上下文构建管线、贡献者机制、Agent 容器、AgentOptions 参数类。骨架代码 30 个文件，编译通过 0 警告 0 错误。
- **AMS 独立项目**（ADR 0013）：`Orange.Ams.csproj` 独立于 `Orange.csproj`，不引用 SK，不引用 OrangeAgent。自建 `AuthorRole` 替代 SK 类型。
- **工具调用自建体系**（ADR 0014）：KernelModule 废弃，全部工具职责归 ToolRegistryModule。新增 19 个源文件（`Tools/` 12 个 + `Context/Records/` 5 个 + `ParseResultEntry` + `UserInputEntry`），60 个测试用例全部通过。
- **AI 服务机制**（ADR 0015-0016）：AiService/IAiServiceClient/AiServiceManager 三层架构、两阶段反序列化、硬错误降级、DeepSeek client。新增 24 个文件，修改 16 个文件，78 个测试全部通过。DeepSeek 模型名更新为 `deepseek-v4-flash`。
- **Agent 核心流程 System**（ADR 0017，实现中）：事件驱动 Flow、FlowSignal 体系、RunFlowSystem、等待层表机制（ADR 0024，if_wait 废弃、layer 保留分组、whenAll/whenAny 等待工具、非阻塞执行）、ToolExecutionSystem fire-and-forget、DebugSystem 上帝机制。实现计划见 `docs/FLOW-SYSTEM-IMPLEMENTATION-PLAN.md`（已 grill 对齐）。
- **端到端运行**（2026-07-02）：RoleModule 填充系统提示词 + InstructionModule 新建指令提示词，Agent 构造函数自动注册贡献者，DebugSystem 扩展工具注册/AI 服务加载/响应展示辅助方法，Playground 控制台项目可交互运行。实现计划见 `docs/END-TO-END-IMPLEMENTATION-PLAN.md`（已 grill 对齐）。
- **桥接层机制实现**（2026-07-03）：引入第四类模块（桥接模块）、FlowEvent 体系、TPL Dataflow 广播、BridgeModule/BridgeSystem、IOutputRenderer、AgentFlowModule 公开 API、DebugSystem 拆分。ADR 0018。新增 7 个源文件（FlowEvent.cs/FlowEvents.cs + Bridges/ 5 个），改造 6 个文件，新增 15 个测试全部通过（总计 107 测试）。
- **流式输出与思考内容输出**（2026-07-03）：端到端流式（IAiServiceClient SSE → AiService 重试 → ApiRequestSystem 旁路 Channel → BridgeSystem 增量渲染）。AiStreamChunk/StreamStartedEvent、IAiServiceClient.SendStreamAsync（默认接口方法）、AiService.SendStreamAsync（Channel+流前重试）、DeepSeekChatClient SSE 解析、ApiRequestSystem.ExecuteStreamingAsync、IOutputRenderer 三方法、ConsoleOutputRenderer _contentStreamed 标志、BridgeSystem async HandleEvent、AssistantRecord.ThinkingContent。ADR 0019。新增 1 个源文件，改造 12 个文件。
- **BasicTools 移植**（2026-07-03，已完成）：旧项目 `BasicToolService` 12 个基础工具移植到 AMS 静态类 `BasicTools`（`[ToolFunction]` 反射注册）。引入 `FileWindowModule`（普通模块 + 上下文/工具可见性双贡献者）、`ConfigModule.WorkspaceRoot`、`ModuleBase.Register` / `Agent.RemoveModule` 普通模块注册注销路径、反射式工具 `ToolCallContext` 注入、`ToolResult` 返回值识别（工具内错误视为结果）。ADR 0020/0021。新增 2 个源文件（FileWindowModule.cs + BasicTools.cs），改造 6 个框架文件，新增 176 个测试全部通过。
- **委托机制迁移 grill（阶段 1）**（2026-07-03）：多 Agent 委托-汇报机制迁移的架构对齐。核心决策（ADR 0022）：Role/委托定义降为框架级全局静态注册表、`RoleRegistryModule` 从 `AgentOptions` 移除（9→8 模块）、`RoleDefinition.CreateRoleModule()` 工厂模式、`RoleModule` 可运行时替换、模块化工具结果模式。`src/CONTEXT.md` 新增"框架级定义"和"模块化工具结果"术语。阶段 1 所有技术断点已解决。
- **委托机制迁移 grill（阶段 2-6）**（2026-07-03）：全部 6 阶段 grill 完成，25 个跨阶段架构决策（D1-D25）。核心决策：`DelegationHandlerModule` 作为必填框架模块加入 `AgentOptions`（D13）、控制流全面复用 tool 调用逻辑——工具方法始终 await 子 Agent 完成，if_wait 切换唤醒方式（D14，**已被 ADR 0024 修订为等待工具控制**）、完成机制无 TCS——SubmitReport 取消 CTS → RunAsync 退出即完成（D15）、全局 Agent 注册表静态类 + ConcurrentDictionary（D6/D7）、Schema 校验选项 C 不引入外部库（D19）、字典模块简化——委托名单由 DelegationProtocolModule 直接贡献（D22）、Playground 中完成所有初始化（D25）。所有技术断点已解决，进入实现阶段。
- **委托机制阶段 1 实现（静态数据层）**（2026-07-03）：框架级定义数据结构 + 注册表 + RoleModule 改造。新建 7 个文件（`src/Definitions/`：`DelegationCategory`/`ReportStatus` 枚举、`RoleDefinition`/`DelegationDefinition` abstract class、`GeneralBusinessRole` sealed 子类（单例）、`RoleDefinitionRegistry`/`DelegationTypeRegistry` 静态注册表）。改造 `RoleModule` 为参数化构造（由 `CreateRoleModule()` 工厂方法生成）。从 `AgentOptions` 移除 `RoleRegistryModule`（9→8 模块）并删除文件。适配全部调用点（`Program.cs` + 4 个测试文件）。3 项目编译 0 警告 0 错误，176 测试全部通过。`GeneralBusinessRole` 白名单阶段 1 为空，阶段 6 填入完整白名单。实现前 grill 确认：阶段 1 范围（1 个 RoleDefinition sealed 子类验证结构，委托 sealed 子类推迟到阶段 6）、文件组织（`src/Definitions/` 目录 + `Orange.Ams` 命名空间）、sealed 子类单例模式。
- **委托机制阶段 2 实现（Agent 生成协议）**（2026-07-03）：`DelegationHandlerModule` + `DelegationHandlerSystem` + `DelegationModule` 基础版。新建 3 个文件（`src/Modules/DelegationHandlerModule.cs` 框架模块、`src/Modules/DelegationModule.cs` 普通模块、`src/Systems/DelegationHandlerSystem.cs` System）。`DelegationHandlerModule` 作为必填框架模块加入 `AgentOptions`（8→9 模块，D13），`Agent` 加 `DelegationHandler` 强类型属性。`StartDelegationAsync` 实现子 Agent 9 模块组装 + 工具池筛选 + 启动 + 等待终止，控制流全面复用 tool 调用逻辑（D14），完成机制无 TCS（D15）。`DelegationModule` Phase 2 基础版持 `FormattedDelegation` + `LinkedCts`。适配 11 处调用点。3 项目编译 0 警告 0 错误，176 测试全部通过。实现前 grill 确认 7 个问题：注册顺序、模块结构、控制流、DelegationModule 结构、子 Agent 组装、返回类型、文件清单。
- **委托机制阶段 3-6 实现 grill 修订**（2026-07-03）：阶段 3-6 进入实现前 grill，对既有 D 决策做 5 项修订（R1-R5）+ 6 项新增决策（N1-N6），详见 ADR 0023。核心修订：`Agent.Destroy()` 完全销毁机制（修订 D6）、查询型工具直接返回（修订 D10）、子 Agent 不可再委托（修订 D13/D23）、DelegationProtocolModule 职责收窄只注入协议提示词（修订 D22）、委托工具走 AllowedToolNames（修订 D24）。新增：全局 AgentRegistry + Agent.Id（N1）、ReportModule 每委托一实例（N2）、委托发现工具 ListDelegations/GetDelegationSchema（N3）、DelegationTools 静态类 4 工具（N4）、DelegationModule 补 ParentAgentId（N5）。范围推迟：存档/读档/重新激活子 Agent（N6）。`src/CONTEXT.md` 术语同步更新（全局 Agent 注册表、Agent 销毁、ReportModule、DelegationProtocolModule、委托工具集、模块化工具结果适用范围修订、DelegationModule 修订）。阶段 3-6 一次性实现中。
- **委托机制阶段 3-6 实现**（2026-07-03）：一次性完成阶段 3-6 全部实现。阶段 3 基础设施：`AgentRegistry` 全局静态注册表 + `Agent.Id`（GUID）+ `Agent.Destroy()` 完全销毁（幂等，释放 Channel/CTS，置 null 强类型属性，注销注册表）+ `ModuleBase.OnDestroy()` 虚方法 + `AgentFlowModule`/`DelegationModule` 覆写 OnDestroy + 销毁守卫（SubmitUserInput/RunAsync 抛 ObjectDisposedException）+ `DelegationModule` 补 ParentAgentId + `ReportModule` 基础版 + `DelegationHandlerSystem` 接入 ReportModule + Destroy 子 Agent。阶段 4 工具层：`DelegationTools` 静态类 4 工具（ListDelegation/GetDelegationSchema 查询型直接返回 JSON；SubmitDelegation/SubmitReport 模块化返回 ToolResult）+ Schema 校验辅助（JSON 合法性 + status 枚举 + 白名单）。阶段 5 上下文贡献：`DelegationModule` IContextContributor（→ goal section，优先度 120）+ `ReportModule` IContextContributor（→ delegation section，优先度 130）+ `DelegationProtocolModule`（→ instruction section，优先度 110）。阶段 6 内置定义：6 委托类型 sealed 子类（GenericDelivery/GenericOperation/CodeResearch/CodeImplementation/DirectoryOperation/WebResearch）+ 6 Role sealed 子类（AdapterRole/GeneralBusinessRole 升级/CodeResearchRole/CodeImplementationRole/DirectoryOperationRole/WebResearchRole）+ Agent 构造时按 Role 注册 DelegationProtocolModule + Playground 初始化注册全部定义 + DelegationTools 工具扫描。Agent 强类型属性改 nullable + 全部调用点适配（`!` 操作符）。3 项目编译 0 警告 0 错误，218 测试全部通过（176 回归 + 42 新增）。

- **非阻塞工具执行与等待层表机制 grill**（2026-07-04）：if_wait 参数设计问题 grill 对齐。核心决策（ADR 0024）：if_wait 彻底废弃、layer 保留为纯分组参数（不再触发唤醒）、所有工具非阻塞执行（flow-level fire-and-forget）、等待层表（Waiting Layer Table，`AgentFlowModule` 中 `List<WaitEntry>`，可序列化兼容持久化）、whenAll/whenAny 注册工具（非阻塞，写等待条目到表）、流程在收到 ToolUpdateSignal（原 ToolResultSignal 重命名）时检查等待层表（AND 语义）、Pending ToolResult 预写入（Status 枚举 Pending/Success/Error/Timeout）、per-ToolFunction 超时（CancellationToken 传递，工具自行处理清理——SubmitDelegation 超时归档子 Agent）、D14 修订（if_wait→等待工具控制）。LayerCompleteSignal 删除。`src/Tools/CONTEXT.md`/`src/Systems/CONTEXT.md`/`src/CONTEXT.md` 全面更新术语。代码未修改，待实现。

- **非阻塞工具执行与等待层表机制实现**（2026-07-04）：ADR 0024 全部 10 阶段实现完成。阶段 1 数据模型：`ToolResultStatus` 枚举（Pending/Success/Error/Timeout）替代 `IsError`、`ToolCallHandle` 移除 `IfWait` 新增 `TimeoutCts`/`DisposeTimeoutCts()`、`ToolResultRecord` 新增 `Status`、`ParseResult` 移除 `HasIfWaitTrue`、`FlowSignals` 中 `ToolResultSignal`→`ToolUpdateSignal`+`LayerCompleteSignal` 删除。阶段 2 等待层表：`WaitEntry`/`WaitMode` 新文件 + `AgentFlowModule` 新增 `RegisterWait`/`ClearWaitTable`/`IsWaitTableEmpty`/`CheckWaitTable`。阶段 3 超时：`ToolFunction.Timeout` 属性 + `ConfigModule.DefaultToolTimeout`（60s）+ `[ToolFunction]` 特性 `TimeoutSeconds`（int，特性不支持 TimeSpan?）+ 子类构造函数传递。阶段 4 注册表：`ToolRegistrySystem.InjectProtocolParams` 仅注入 layer（跳过 whenAll/whenAny）+ `ToolRegistryModule` 删除 `TrySignalLayer`/`HasIfWaitTrue` + `LayerState` 移除 `SignalPosted`。阶段 5 执行：`ToolExecutionSystem` 无条件投递 `ToolUpdateSignal` + 超时 `OperationCanceledException` 捕获 + `DisposeTimeoutCts`。阶段 6 解析：`ReplyParseSystem` 写入 pending `ToolResultRecord` + 移除 if_wait 提取。阶段 7 流程：`RunFlowSystem` 等待层表驱动控制权交换（自驱动 while 循环）。阶段 8 等待工具：`WaitTools` 静态类（whenAll/whenAny）+ Playground 注册。阶段 9 委托超时：`DelegationHandlerSystem` 返回 `ToolResult.Timeout`（已汇报时仍返回汇报结果）。阶段 10 测试：适配全部现有测试（IsError→Status、ToolCallHandle 构造函数、移除 TrySignalLayer/HasIfWaitTrue 测试）+ 新增 `WaitTableTests`（8 个测试）+ `LayerWakeLogicTests` 删除（替换为 WaitTableTests）。3 项目编译 0 警告 0 错误，213/218 测试通过（5 个 StreamingTests 失败为 .NET 10 ANSI 转义码环境问题，与 ADR 0024 无关）。

- **归档/读档/唤醒机制 grill**（2026-07-04）：完整归档机制架构 grill 完成，15 个架构决策（ADR 0025）。核心决策：三层术语分层（序列化/存档/归档）、IArchiveSerializable 接口（JsonObject + 实例方法）、可持久化状态 vs 运行时对象（模块代理 + 内部记录类型嵌套）、ArchiveModule 框架模块（第 10 个必填）、存档 ID = AgentID + 版本号、归档不包含销毁（销毁是框架独立操作）、归档原因（运行时中断/完成汇报，HasReport 区分）、读档两种语义（自动恢复/不恢复）、唤醒 = 读档 + replace/inject（LoadAgentArchive 工具）、汇报后归档替代 Destroy、递归归档/读档叶子→根、模块重建（无参构造 + 字段可设置）、Agent.Id 读档注入、IArchiveStore 存储抽象、ArchiveSystem（技术执行）vs DelegationHandlerSystem（生命周期编排）职责边界。持久化断点全部清除。`src/CONTEXT.md` 术语全面更新。进入实现阶段。

- **阻塞默认执行与异步工具机制 grill**（2026-07-05）：反转 ADR 0024 核心决策——从"非阻塞默认 + whenAll/whenAny 显式等待"变为"阻塞默认 + async_exec 显式异步"。6 个 grill 决策：(1) 阻塞默认——有工具调用 return 等 `LayerCompleteSignal`，不 continue；无工具调用 + 无未完成阻塞 layer → FlowIdle；(2) `_isFlowIdle` 去重——FlowIdle 时 true，UserInputSignal 时 false，`LayerCompleteSignal` 到达时 true→忽略（解决多 layer 同时完成的冗余信号）；(3) `async_exec` 工具——解析阶段处理，不产生 Handle，标记 layer 异步，layer 必须已存在（不存在→Error），不注入协议 layer 参数，不纳入 Role 白名单；(4) `ConversationModule` 实现 `IToolVisibilityContributor`——有 `ToolResultRecord` 时贡献 `async_exec`；(5) 废弃 whenAll/whenAny/等待层表/ToolUpdateSignal/WaitEntry；(6) 信号投递粒度从 tool 级改为 layer 级——`LayerState` 新增 TotalCount/CompletedCount/IsAsync，阻塞 layer 完成投递 `LayerCompleteSignal`。ADR 0024 标记 superseded。`src/Systems/CONTEXT.md`/`src/Tools/CONTEXT.md`/`src/CONTEXT.md`/`src/Context/CONTEXT.md` 术语全面更新。进入实现阶段。

- **阻塞执行表与工具读档重试机制 grill**（2026-07-05）：ADR 0026 引入的持久化断点（阻塞执行表、pending 工具存档、工具重试机制、SubmitDelegation 特殊路径）grill 完成，9 项决策（ADR 0027）。核心决策：(1) 不做错误重试——错误结果直接传 agent，LLM 自行用新工具重试；(2) 读档重试 = `ToolFunction.RestorePendingAsync` 虚方法（默认重建 Handle 走 `ToolExecutionSystem` 正常路径），委托工具走 `RestoreDelegationAsync`（`RestoreStrategy` 标记分流，职责归 `DelegationHandlerSystem`）；(3) 读档后流程控制按存档状态分类——空闲不启动流程，工具执行中按四类（阻塞/异步 × 非委托/委托）处理；(4) 恢复编排归 `ArchiveSystem.RestoreFlowStateAsync`（静态，合并删除 `RestoreArchivedChildren`，递归）；(5) 阻塞执行表存 `AgentFlowModule`（存档快照，运行时不持有，从 `ToolRegistryModule.GetLayerSnapshots()` 拉）；(6) `ToolCallContext` 加 `LayerId` + `ReportModule` 加 `LayerId`（建立委托 layer↔ReportModule 关联）；(7) `RestoreDelegationAsync` 加 `parentLayerId`/`layerIsAsync` 参数决定父侧信号投递。`src/CONTEXT.md`/`src/Tools/CONTEXT.md`/`src/Systems/CONTEXT.md` 术语更新。进入实现阶段。

- **阻塞默认执行与异步工具机制实现 + 阻塞执行表与工具读档重试机制实现**（2026-07-05）：ADR 0026 + ADR 0027 全部 9 阶段实现完成。阶段 1 信号体系：`ToolUpdateSignal` 废弃 → `LayerCompleteSignal`（持 LayerId）；`LayerState` 新增 TotalCount/CompletedCount/IsAsync；删除 `WaitEntry`/`WaitMode`。阶段 2 异步工具：删除 `WaitTools`（whenAll/whenAny）；新建 `AsyncExecTool`（解析阶段处理，不产生 Handle）；`ConversationModule` 实现 `IToolVisibilityContributor`（有 ToolResultRecord 时贡献 async_exec），`ToolRegistrySystem` 按工具名特殊处理 async_exec 可见性（不破坏 FileWindowModule 限制型贡献者契约）。阶段 3 工具执行：`ToolRegistryModule` 计数判定（AllocateLayer TotalCount=0、RegisterToolCall 递增、IsLayerComplete=CompletedCount==TotalCount、IncrementCompleted、HasPendingBlockingLayer、GetLayerSnapshots、SetLayerAsync）；`ToolExecutionSystem` layer 级信号投递（CompletedCount==TotalCount && !IsAsync → LayerCompleteSignal）；`ReplyParseSystem` 识别 async_exec 走解析阶段处理；`ToolRegistrySystem.InjectProtocolParams` 跳过 async_exec。阶段 4 流程：`RunFlowSystem` 阻塞默认 + `_isFlowIdle` 去重；`AgentFlowModule` 删除等待层表全部字段/方法。阶段 5 恢复机制：`RestoreStrategy` 枚举 + `ToolFunction.RestorePendingAsync` 虚方法 + 特性/FromMethod/FromDelegate 链。阶段 6 layer 关联：`ToolCallContext.LayerId` + `ReportModule.LayerId` + `SubmitDelegation` 标记 Delegation + `StartDelegationAsync` 加 layerId 参数。阶段 7 归档：`LayerSnapshot` record + `GetLayerSnapshots` 实现 + `AgentFlowModule` blockingLayers 序列化 + `ArchivedBlockingLayers` + `BlockingLayerEntry`。阶段 8 恢复编排：`ArchiveSystem.RestoreFlowState`（合并删除 RestoreArchivedChildren，分类恢复 + SetLayerAsync 恢复异步标记 + 委托递归读档）+ `RestoreDelegationAsync` 加 parentLayerId/layerIsAsync（完成后非异步投递父侧 LayerCompleteSignal）。阶段 9 测试：删除 `WaitTableTests`；适配 `FlowSystemTests`/`ToolRegistryModuleTests`；新增 `LayerStateTests`/`AsyncExecTests`/`BlockingFlowTests`/`RestoreStrategyTests`/`BlockingLayerArchiveTests`/`RestorePendingTests`（29 个新测试）。3 项目编译 0 警告 0 错误，229 测试全部通过（含 StreamingTests 环境恢复 9 个）。ADR 0024 残留全部清除（WaitEntry/ToolUpdateSignal/whenAll/whenAny/等待层表方法无代码引用）。

- **唤醒阻塞化修订**（2026-07-05）：推翻 ADR 0027 实现时"唤醒是异步操作不阻塞父流程"的决策——所有工具默认阻塞（ADR 0026 原则一致性）。`ReactivateChildAsync` 从 fire-and-forget（`_ = RestoreDelegationAsync`）改为阻塞 `await RestoreDelegationAsync`，`LoadAgentArchive` 工具像普通工具一样阻塞等待子 Agent 完成（除非所在 layer 被 async_exec 标记异步）。`parentLayerId=null` 保留但原因变为**避免双重信号**：LoadAgentArchive 工具本身在阻塞 layer 中执行，await 返回后由 ToolExecutionSystem 按正常机制递增计数并投递 LayerCompleteSignal；若 RestoreDelegationAsync 也投递则双重信号。读档恢复路径（RestorePendingDelegations）不变——仍 fire-and-forget + 投递父侧信号（因无工具调用在 await）。更新 `ADR-0026-0027-IMPLEMENTATION-PLAN.md`/`src/CONTEXT.md`/`ReportModule` 注释/`DelegationHandlerSystem` 注释/`DelegationTools.LoadAgentArchive` 特性描述。

- **Avalonia UI 桥接层骨架**（2026-07-16，ADR 0033）：为 AMS 框架增加桌面图形化宿主。新建 `Orange.Ams.UI` 项目（Avalonia 12.1.0 + net10.0 + Fluent 主题）。内核改动 3 处：`BridgeModuleBase` 新增 4 个 abstract 公开 API（Q6 决策）、`AgentRegistry` 新增生命周期事件、`IExternallyEditable` 编辑接口 + `EditSnapshotWriter`/`Reader`（泛型递归）。app 层改造：`OrangeApp.CreateMainAgent`/`LoadMainAgent` 加 `bridgeFactory` 参数，`Bridge` 属性类型升 `BridgeModuleBase?`。UI 项目骨架：`AvaloniaBridgeModule`（override 四公开 API）+ `AvaloniaBridgeSystem`（多 agent BroadcastBlock 动态 LinkTo + `Dispatcher.Post` 投递 ViewModel）+ 三栏 Views/ViewModels（左 agent 树 + 中对话 + 右 Inspector）+ 编辑策略注册表框架（`IEditStrategy`/`EditStrategyRegistry`/`GenericEditStrategy`）+ Unicode 转码工具。编译 0 错误，Playground 回归通过。10 个实现断点待后续阶段（BP1-BP10），详见 ADR 0033。

- **grill-mechanism-to-new-delegation 实现**（2026-07-19，ADR 0035）：grill 模式完整迁移到委托后端体系，6 阶段实现。数据层：TaskKBStore file_id 归属模型 + CONTEXT 继承统一只读 + 默认注入父一级回归（S1 裁定推翻 Q5/Q8/Q16）+ context_extra_inheritance 表 + 全树搜索。模块层：KBConnectorModule 加 OverrideFileId + IToolVisibilityContributor（7 工具）+ SetStore + QueryInheritedEntries；新建 GrillBackendModule（持临时父+配对信号）+ GrillAnswererModule（持 AnswerComplete）+ GrillDelegationModule 加 IToolVisibilityContributor（AskQuestion/SwitchToImplementation）。工具层：GrillFlowTools 6 工具（AskQuestion 阻塞信号/AnswerComplete 解除/SwitchToImplementation 客观守门/WriteContextEntry file_id/WriteImplementationDoc 委托绑定/InheritContext 代父执行）。Role 层：GrillAlignerRole（提问+守门）+ GrillAnswererRole（代父回答+文档写入）。后端层：GrillBackend 三件套（Definition/Module/System）并行于 SubAgentBackend，EnsureTempParent 创建临时父，SubAgentBackendSystem 自检测 grill 模式。归档层：TKB .db 二进制附件归档（BackupTo + SaveBinaryAttachment/LoadBinaryAttachment + RestoreFromArchive）+ IArchiveStore.BaseDirectory。编译 0 错误，348/360 测试通过（12 个预存失败）。

- **App 层封装与层级配置管理系统 grill**（2026-07-06）：引入 app 层 + 层级配置管理系统的架构 grill 完成，ADR 0029。两部分决策：(1) **App 层封装**——新项目 `Orange.Ams.App` 依赖 `Orange.Ams` 内核库，`OrangeApp` 类作为框架运行时具象化入口（`new` + `Initialize` + `CreateMainAgent`/`LoadMainAgent` + `RunAsync`），app 与主 Agent 1:1 但主 Agent 用户选择新建/读档，app 持桥接（默认命令行可替换），宿主无关（不含输入循环）。内核/app 代码边界：桥接抽象留内核，具体实现移 app；全局配置管理器 + 配置基类留内核，框架级配置子类归 app。(2) **层级配置管理**——`ConfigBase` 基类（黑板字典 + JSON reader/writer I/O）+ 子类强类型字段；四层覆盖（框架级全局配置管理器静态类 → 任务级 `TaskConfigModule` 普通模块向上搜索 agent 树 → Role/委托定义级内联 → 单 agent 级 `ConfigModule` 自持特例最高优先级）；`ConfigModule` 改造为配置快照视图（持 `Dictionary<InstanceId, ConfigBase>` 外部只读）；`ConfigSystem` 附着 `ConfigModule` 负责合并（延迟到 Agent 构造末尾）；拉模式全量拉取；reload 显式调用；归档内联快照 + 读档静态工厂方法重建；`TaskConfigModule` 作为普通模块不区分主/子 agent。12 个 grill 问题全部对齐，8 个否决替代方案。`src/CONTEXT.md` 新增 App 层封装 + 层级配置管理章节 + ConfigModule 定义更新。进入实现阶段。

### 循环项目规划者（LPP）宏观 grill 完成

- **LPP 宏观 grill**（2026-07-21，宏观决策完成）：引入循环项目规划者（LPP）--五阶段循环流程的重量级根 Agent。宏观决策：(1) 重构 PhasedPlanningBackend 支持任意阶段间切换（[阶段转换声明](../src/CONTEXT-delegation.md)，出/入转换双向声明，非法转换拒绝）；(2) 统一术语"规划者"；(3) LPP 直接替代 AdapterRole 作为根 Agent（非委托类型），直接创建 + 轻量阶段管理模块（框架模块，非 DelegationBackendModule 子类）；(4) ProjectPlanningDelegation 降级为目录/类库级规划者，被 LPP Phase 3 按任务颗粒度分流委托（文件级/类级->ProjectPlanning，方法级->CodeImplementation）；(5) 从 CodeResearchRole 拆分代码搜索者（CodeSearcherRole，搜索+目录总结）和代码分析者（CodeAnalyzerRole，有主题代码分析，可委托搜索者），工具白名单均为只读工具，分析者额外持委托工具；(6) LPP 原生具备 double-grill 需求对齐能力，Phase 1 末尾 grill 用户，跨循环渐进式；(7) Phase 4 LLM 自主判断退出条件，最大循环 5 次，无超时；(8) 用户中断注入暂缓。`src/CONTEXT-delegation.md` 新增 LPP 骨架章节 + 阶段转换声明术语 + 更新多阶段委托后端/任务阶段/阶段转换/阶段转换工具条目 + 代码搜索者/代码研究者骨架。后续分三次 grill 填充具体决策：Grill 1 后端基础设施重构 / Grill 2 LPP 主体设计 / Grill 3 委托类型与 Role 拆分+集成适配。

- **LPP Grill 1：后端基础设施重构**（2026-07-22，需求+实现 grill 完成并实现）：阶段管理模块提取 + PhasedPlanningBackend 重构 + 桥接层 LPP 注入接口。7 个需求 grill 决策 + 6 个实现 grill 决策。核心变更：(1) 新建 `PhaseManagementConfig`（PhaseRoleIds + OutTransitions + MaxLoopCount，仅显式出转换，入转换推导）+ `PhaseManagementModule`（普通模块，IContextContributor(105) + IToolVisibilityContributor，持阶段状态+转换声明+循环计数器，TryAdvance/TryTransitionTo 直接调 RoleModule.SwitchRole 同步切换，共享可见性 Build() 延迟注册，归档自行持久化）；(2) `PhasedPlanningBackendConfig` 用 `PhaseManagement: PhaseManagementConfig` 替换 `PhaseRoleIds`；(3) `PhasedPlanningBackendModule` 精简为仅保留 child agent 生命周期（ChildAgentId/LinkedCts），移除全部阶段管理逻辑；(4) `PhasedPlanningBackendSystem` ExecuteAsync 创建+注册 PhaseManagementModule 到 child agent，RestoreAsync/ReactivateAsync 从 PhaseManagementModule 读取；(5) `AdvancePhase` 工具改为直接 `GetModule<PhaseManagementModule>` 查找（移除 DelegationModule 间接路径），可见性由 PhaseManagementModule 贡献（从 Role 白名单移除）；(6) `OrangeApp.InjectRuntimeDependencies` 检测 PhaseManagementModule 扩展工具注册到所有阶段 Role 并集（CreateMainAgent 签名不变，桥接层负责注入）；(7) 循环计数器：转换目标 phase index < 当前时递增，达 MaxLoopCount 拒绝。`src/CONTEXT-delegation.md` 新增"阶段管理模块""阶段管理配置"术语 + 更新"多阶段委托后端""阶段转换声明""阶段转换""共享阶段可见性""阶段转换工具"术语。新建 2 文件，修改 8 文件，3 项目编译 0 错误 0 警告，23 测试全部通过。

- **LPP Grill 2：LPP 主体设计**（2026-07-22，需求+实现 grill 完成并实现）：五阶段 Role 定义 + 循环退出机制 + LoopCount 自动重置 + 原生 grill + 委托路由 + UI/Playground 集成。9 个需求 grill 决策 + 8 个实现 grill 决策。核心变更：(1) 新建 `LppRoles.cs`（5 个 sealed RoleDefinition 子类：LppInfoRole/LppPlanningRole/LppExecutionRole/LppReviewRole/LppAftermathRole，各持独立 PromptText + AllowedToolNames + AllowedDelegationTypes）；(2) `PhaseManagementConfig` 新增 `ExitPhaseIndex`（退出态阶段索引，LPP=3）+ `PhaseManagementModule` 新增 `NotifyUserInput()`（退出态收到新 UserInput 时自动重置 LoopCount=0，由 `AgentFlowModule.SubmitUserInput` 调用，LLM 不感知）；(3) 循环退出机制：不调 AdvancePhase = 退出循环 -> FlowIdle -> 等待用户输入（热重启）；(4) LPP 原生 grill：自然对话式，Phase 1 LLM 直接向用户提问，跨循环渐进式通过共享可见性实现；(5) Phase 3 委托路由：文件级/类级->ProjectPlanning，方法级->CodeImplementation；(6) Phase 4 验收：CodeResearch review + ExecuteShell 硬验收，通过=回复用户退出，失败=AdvancePhase->Phase 5；(7) Phase 5 善后：RequestContextCompression + CloseFileWindow + UpdatePlan 标注失败原因；(8) Playground 添加 LPP 创建路径（选项 3），UI 项目入口改为 LPP Agent。`src/CONTEXT-delegation.md` LPP 骨架条目更新为具体定义 + 阶段管理配置/模块追加 ExitPhaseIndex/NotifyUserInput。新建 1 文件，修改 6 文件，3 项目编译 0 错误 0 警告，385/385 测试通过。

- **多模态输入支持实现**（2026-07-24）：6 阶段全部完成，支持图片/音频输入到 AI 服务。新建 7 个文件（`IVisionCapable.cs`/`IAudioCapable.cs` 模态接口、`ExtendedModalityEntry.cs` 拓展模态条目、`IExtendedModalityContributor.cs` 拓展模态管理器接口、`ImageContextModule.cs`/`AudioContextModule.cs` 模态上下文模块、`ModalityTools.cs` 4 个模态工具、`MultimodalTests.cs` 12 个测试）。修改 11 个文件（`AiRequest` 加 `ModalityRegistries`、`RoleDefinition`/`RoleModule` 加 `RequiredModalities`、`AiService` 加 `ModalityCapabilities` + `ApplyModalityContent`、`ContextManagerModule` 加拓展模态贡献者注册表、`ContextBuildSystem` 加 phase 2、`ContextAdapter` 加模态注册表构建、`AiServiceManager.SelectService` 加模态过滤、`AiServiceSelectionSystem` 加模态参数构造、`ApiRequestSystem` 传模态参数 + 错误提示、`OrangeApp` 注册 `ModalityTools`）。核心架构：两阶段构建（phase 1 注入占位 message + phase 2 产出拓展模态条目）-> 模态注册表按接口类型分组 -> 服务选择模态过滤（`IsSubsetOf`）-> `ApplyModalityContent` 调用 client 模态接口原地编辑消息（GUID 匹配替换占位）。向后兼容：无模态内容时 `ModalityRegistries=null`，`SelectService` 无过滤。`src/AiService/CONTEXT.md` 模态接口条目修正（旧描述与实现不符）、`src/Tools/CONTEXT.md` 新增 ModalityTools/ImageContextModule/AudioContextModule 条目、`src/CONTEXT.md` 模块化工具结果适用范围扩展。3 项目编译 0 错误 0 警告，12/12 多模态测试通过，382/384 全量测试通过（2 个预存失败与多模态无关）。

- **Tool 注册重构实现**（2026-07-31）：消除子 Agent 构造时访问父 Agent 注册池的隐式依赖，工具按注册来源分三类（框架级全局静态 / Agent 级动态 / 包装工具），通过 `IToolProvider` 接口统一多源查询。新建 3 个文件（`IToolProvider.cs` 接口、`FrameworkToolRegistry.cs` 全局静态注册表、`DynamicToolModule.cs` 动态工具注册表骨架）。修改 8 个文件：`ToolRegistryModule` 实现 `IToolProvider` + provider 列表 + `LoadFrameworkTools`/`GetToolFromAnyProvider`/`GetAllToolsFromAllProviders`；`ToolReflectionScanner` 改为接收 `Action<ToolFunction>` 回调；`ToolRegistrySystem.GetRawVisibleTools` 改为多源聚合（`GetAllToolsFromAllProviders`）；`ToolExecutionSystem` 改为 `GetToolFromAnyProvider` 跨 provider 查找；`McpConnectionModule` 实现 `IToolProvider` + `Dictionary<string, ToolFunction>` 替换 `HashSet<string>`；`McpLoader` 注册工具到 `McpConnectionModule`（不再注册到 `ToolRegistryModule`）+ `RegisterProvider`/`UnregisterProvider`；`SubAgentBackendSystem` 删除 `BuildChildToolRegistry` + `s_inquiryToolNames`，改用 `LoadFrameworkTools()`；`ArchiveSystem.InjectRuntimeDependencies` 改用 `LoadFrameworkTools()`；`OrangeApp` 改为 `RegisterFrameworkTools()` 注册到全局注册表（`Initialize` 中调用）+ `LoadFrameworkTools()` 拉取到 Agent。核心设计：框架全局注册表（静态类）持有 `ToolFunction` 实例 -> Agent 构造时 `LoadFrameworkTools()` 全量拉取（不过滤，可见性负责调用合法性）-> `McpConnectionModule`/`DynamicToolModule` 作为 `IToolProvider` 注册到 `ToolRegistryModule` -> 可见性聚合和执行查找遍历所有 provider。`src/Tools/CONTEXT.md` 全面更新工具注册表/可见性/执行流程术语。3 项目编译 0 错误 0 警告，382/384 测试通过（2 个预存失败与 LPP Role 变更相关）。

- **句柄统一读档实现（R9）**（2026-08-09，ADR 0040）：读档触发去中心化——静态编排（`ArchiveSystem.RestoreFlowState`/`RestoreFromHandleArchives`/`RestoreLegacyFlowState`）完全删除，递归读档下沉到 `AgentHandle.Restore(bool recursive, AgentArchiveMetadata? meta = null)`（句柄读档接口）。核心变更：(1) 每 agent 句柄自包含"激活自己 + 递归子句柄"（父句柄调子句柄 `Restore(true)` 隐式递归，无显式编排）；(2) 激活/续跑分离——根句柄（`BackendSystem==null`）仅 meta 续跑分流（ReadyToRetry→RequestRetry / 带输入→SubmitUserInput），子句柄 `await BackendSystem.RestoreAsync(this, meta)` 激活（`RestoreAsync` 本体不改，仅调用方式 fire-and-forget→await）；(3) tool/临时父恢复（`RestoreToolHandle`/`RestoreTempParent`）作为句柄方法体内部逻辑复用（不句柄化）；(4) 宿主触发——`AvaloniaBridgeModule.Start` 经 `_rootHandle.Restore(true, rootMeta)`（`LoadRootHandleMetadata` 留桥接层），`AgentBuilder.Load` 不设 skipRestore=true（P5：设 true 会跳 MCP/动态包 + 展示模式）；(5) `BuildAgentFromArchive` 尾部不再触发恢复。`Handles/CONTEXT.md` 新增"句柄读档接口"术语 + 修订"递归读档/单 agent 读档"。核心库/UI/app/测试 4 项目编译 0 错误，873 测试全部通过（867 基线 + 6 R9 新增）。
- **上下文注入条目与注入可见性**（2026-08-12）：委托/汇报、skill 窗口内容从通用 `SingleMessageEntry`（author=user）改为独立新条目类型 `ContextInjectionEntry`（`src/Context/ContextInjectionEntry.cs`，包裹 `UserRecord`，ownerID=写入/创建时快照，不持久化），经 `RecordPostProcessModule` 后处理按通用 Role 可见性规则统一过滤（仅 ContextManagerRole 内容切回其他 role 后隐藏，其余保留）。扩展点：`DelegationBackendModule.RegisterInjectionVisibilityHandler` 虚方法（`Agent.RegisterBackendModule` 单点触发，默认注册 "delegation-report" tag，子类可重载）+ `RecordPostProcessModule` 按 tag 路由 handler + 内置默认 handler 兜底。汇报 ownerID 经 `ResolveReportOwnerRoleId()` 虚方法解析：默认当前 role，内部委托覆写返回 `OriginRoleId`（生成委托的原 role，切回后汇报可见）。skill 窗口（tag="skill-window"）与 skill 编辑窗口（tag="skill-edit-window"）走默认 handler。记忆/工作区文档保持 `SingleMessageEntry` 不变。`src/Context/CONTEXT.md` 新增"上下文注入条目"术语 + `src/CONTEXT-delegation.md` 修订"通用 Role 可见性机制"。内核/App/UI 编译 0 错误，944 测试全部通过（935 基线 + 9 新增）。grill 文档见 `grill/context-injection-entry/`。
- **上下文注入模块外部可编辑与注入缓存**（2026-08-12）：SkillModule/MemoryModule 引入注入缓存模式（内存态中间层 + bool 失效标记），四个注入模块（SkillModule/MemoryModule/HardInfoTableModule/PlanDocumentModule）实现 `IExternallyEditable`（面向用户，排除面向 agent 的 SkillEditModule 等）。核心变更：(1) `SkillModule`：`FormattedContent`→`CachedContent`、删除 `IsStaticSource`（静态模式并入缓存，无自动复活）、新增 `CacheInvalidated`；Build 缓存逻辑（空或失效→文件型从 SkillRegistry 同步重建+清标记；重建失败保留旧缓存+清标记；MCP 型保留标记等下次打开刷新）；归档新键 cachedContent/cacheInvalidated + 旧键 formattedContent 迁移回填；(2) `SkillRegistry.LoadIntoAgentAsync` 抽取共享拉取逻辑 `ResolveSkillContentAsync` + 已打开失效模块异步刷新；(3) `McpEnhancedBackendSystem.LoadSkillAsync` 复用 `LoadIntoAgentAsync`（消除 ExtractPromptText/StripFrontMatter 重复）；(4) `MemoryModule`：新增 CachedContent/CacheInvalidated，Build 读源格式化建缓存（编辑不回写源），归档新增键；(5) `HardInfoTableModule`/`PlanDocumentModule` 实现 IExternallyEditable（硬信息表快照全字段数组，Apply 按 hardInfoId 匹配/新建/删除）。`src/Context/CONTEXT.md` 新增"注入缓存"/"缓存失效"术语 + `src/CONTEXT.md` 新增"Skill 窗口模块"术语。4 项目编译 0 错误 0 警告，958 测试全部通过（944 基线 + 14 新增）。grill 文档见 `grill/上下文注入模块外部可编辑与缓存/`。
- **外部删除接口 + 数组元素复制**（2026-08-12）：外部删除机制完整落地。核心变更：(1) 新建 `IExternallyDeletable`（`src/Editing/`，与 IExternallyEditable 平行）+ `Agent.GetDeletableModules()` 扫描过滤（普通/后端模块允许，核心/框架/桥接排除）+ `ModuleBase.DeleteSelf()` 虚方法默认完整注销（上下文贡献者 + 工具可见性贡献者 + 容器移除）；(2) `DelegationBackendModule` 实现 IExternallyDeletable，`ResolveChildAgentId()` 上提到基类（default 空），DeleteSelf 子 agent 型递归销毁子 agent + `IArchiveStore.DeleteSubAgentArchives` 清归档（FileSystem 删整目录 / InMemory 删键 + meta 子树移除）；(3) MemoryModule/SkillModule 类声明加接口（继承默认实现），SkillEditModule 不实现；(4) 桥接层 `DeleteModule` 门户 + `DeleteResult` + `AgentInfoDto.DeletableModules`（CanDelete 按 FlowState 置灰）；(5) UI 监视器"可删除模块"列表（可编辑模块列表下方）+ 确认窗口（委托后端提示销毁子 agent + 清归档）；(6) GenericEditStrategy 数组元素新增"复制"按钮（DeepClone + Insert(index+1) + Size 同步）。`src/CONTEXT.md` 新增"外部可编辑接口"/"外部删除接口"术语。4 项目编译 0 错误 0 警告，965 测试全部通过（958 基线 + 7 新增）。grill 文档见 `grill/ui-module-delete/` + `grill/ui-form-inference-array-nested/`。
- **数组表单化（双数组 + 索引对齐）**（2026-08-12）：解决数组向编辑快照暴露时"全字段可被非法修改 vs 可变字段无法对齐原结构"的矛盾。核心变更：(1) 新建 `ArrayFormalizer` 静态 helper（`src/Editing/ArrayFormalizer.cs`）——`Formalize`（两等长数组→两个[索引包装]对象，元素必须 JsonObject）+ `Deformalize`（按 `_index` 键级合并回完整数组）+ `IsIndexPacked` 判定 + 键名常量 `_index`/`_count`/`_items`；(2) `GenericEditStrategy` 双数组改造——`BuildFields` 识别 `xxx`+`xxxMutable` 键对（非包装→字段级错误阻断保存），新增 `BuildFormalizedArrayEditor`（以可变数组推断表单、Size/删除只动可变数组、复制双数组同步、保存时 Deformalize 写回全字段键）；(3) `HardInfoTableModule.WriteSnapshot` 暴露双键 `entries`（全字段包装）+ `entriesMutable`（content/desc/kind 可变包装），`ApplySnapshot` 不变读完整数组。`src/CONTEXT.md` 新增"表单化"/"索引包装"/"反表单化"/"可变字段"/"不可变字段"术语。内核/App/UI 编译 0 错误 0 警告，974 测试全部通过（965 基线 + 9 新增）。grill 文档见 `grill/ui-array-formalize/`。
- **AI 服务路由简化模型重构**（2026-08-13）：废弃 lambda+打分机制（实测缓存率约 85%、权重难调优），改为「关键词路由 + 缓存优先 + 路由令牌独占」。核心变更：(1) 新建 `RoutingKeyword` 枚举（`Max`/`HighQuality`/`Value`/`Cheapest`），`RoleDefinition` 以 `Keyword`+`CachePreferring` 替代 `ScoringWeights`（删除 `ResolveScoringLambda`）；(2) `AiService`/`AiServiceInfo` 新增 `CachePreferring`（缺省 false）；(3) `AiServiceManager` 删除 `SelectService`/`UpdateCacheMapping`/缓存命中率双表，新增 `TokenMappingTable`（token↔服务双向索引）+ `AcquireToken`/`GetServiceByToken`/`TouchToken`/`RemoveToken`，三段筛选（候选集→关键词→独占）+ 30 分钟惰性释放；(4) `RoleModule` 新增 `Guid? RoutingToken`，`ApplyRole` 切换清空；`RoleSwitchSystem` 切前删映射；(5) `ApiRequestSystem` 循环改造（申请/复用 token→发送→TouchToken / 出错 RemoveToken→重申请）；(6) 30 个 Role 源码 + 30 个 roles/*.json 迁移（最强=AdapterRole，高质量+true=长上下文实现类，等）。`src/AiService/CONTEXT.md` 新增"关键词/缓存优先/路由令牌/服务独占/有缓存无缓存/令牌映射表"术语，旧"服务评分 lambda/缓存命中率"标记已废弃。内核/App/UI 编译 0 错误 0 警告，1001 测试全部通过（987 基线 + 14 新增 RoutingTests）。grill 文档见 `grill/ai-service-routing/`。
- **agent 任务句柄中心化重构**（2026-08-13，进行中·运行时部分完成）：将"每 agent 一个 HandleManager + 隐式句柄树（TargetAgentId/AgentRegistry 递归）"重构为以 **agent 任务（AT）** 为中心的纯句柄树。核心变更：(1) 新建 `AgentTask`（`src/Handles/AgentTask.cs`，持根句柄 + 句柄树字典）+ `HandleTreeDictionary`（`dict<句柄, List<句柄>>` 父→子列表，删除唯一入口 `RemoveChild(parent, child)` 带后代 fail-fast 检测）；(2) `Agent` 删除 `HandleManager` 属性、新增 `AgentTask`/`MainHandle`；`AgentOptions` 移除 `HandleManagerModule`（11→10 模块）；(3) 句柄基类 `Handle.Manager` 改为持 `AgentTask` 引用（自注销）；agent 句柄 `Owner`→`TargetAgent`（持指向的 agent 引用、删生成者引用），tool 句柄补 `Owner`；(4) 句柄申请收敛到 AT（`CreateToolHandle/CreateAgentHandle/CreateTempAgentHandle(parent, ...)` 申请即注册），调用点（ReplyParseSystem/ToolFunction/ToolRegistryModule/DelegationBackendFactory/GrillBackendSystem）改造；(5) 根句柄由 AT 创建并托管主 agent 运行（`AgentTask.RunAsync`），桥接层 `Start` 改经 AT，子 agent 继承父 AT；(6) `HandleManager`/`HandleManagerModule`/`IHandleManager` 三件套 `#if false` 屏蔽保留（历史参考）；stop/prestop/读档编排 + 归档序列化/读档重建/`root-handle.json` **断裂**（`#if false`），随后做归档重构。内核/App/UI 编译 0 错误 0 警告。`src/Handles/CONTEXT.md` 新增"agent 任务/句柄树字典/纯句柄树/句柄运行主体"术语。grill 文档见 `grill/agent-task-handle-center/`。
- **上下文 section 排列优化（缓存命中率）**（2026-08-19，grill/context-section-ordering 全部完成）：三区排列 + role 系统提示词职责转移 + 双对话历史切分。核心变更：(1) `BuildContext.DefaultSectionOrder` 重排为三区——前缀区（system/instruction/delegation-workflow/context-prompt/conversation-long，会话内永久稳定+追加式）、中间区（hard-info-table/phase/role-prompt/document/goal/delegation/inquiry/review-input，可变化不参与前缀缓存）、末尾区（conversation/doc-location/plan，注意力最强）；移除无消息注入的 tool/operation-log section；(2) R4 role 不再提供系统提示词——InstructionModule 基础指令成为唯一 system（注入 system section），RoleModule PromptText 改 User role 注入新增 role-prompt section；其余 9 处 AuthorRole.System 全部改 User role（ContextPromptModule/HardInfoTableModule/PhaseManagementModule/DocManagerModule/Grill×3/WorkspaceModule/ReflectSubjectModule）；GrillSubset 为基础指令变体保留 system；(3) S5 DelegationModule WorkflowPrompt 从 FormattedDelegation 拆出，独立注入新增 delegation-workflow section（DelegationFormatter.Format 移除工作流程段）；(4) S6 ConversationModule 按字数从末尾贪婪切分（阈值 3000 字，条目为单位）——最新段注入 conversation（末尾区）、其余注入新增 conversation-long（前缀区），不足阈值全入 conversation；(5) S7 CompressionModule/RecordPostProcessModule 投影与可见性过滤覆盖双对话历史 section；(6) S8 ContextAdapter.ToAiRequest 增加 system 唯一且首条防御校验。`src/Context/CONTEXT.md` 新增"前缀区/中间区/末尾区/长期对话历史/最新对话"术语 + `src/CONTEXT-delegation.md` 新增"委托工作流程"术语。内核/App/UI 编译 0 错误 0 警告，948/949 测试通过（唯一失败 `BuiltinVersionTests.GeneratedRoles_EquivalentToBuiltInDefinitions` 为预存角色 JSON 与代码 PromptText 不同步，与本任务无关）。grill 文档见 `grill/context-section-ordering/`。

### 下一步（后续 grill 候选）

按推荐推进顺序：

| 顺序 | 话题 | 依赖 |
|------|------|------|
| ~~1~~ | ~~**委托机制实现**（阶段 1-6 全部完成）~~ | ~~已完成~~ |
| 2 | **阻塞默认执行 + 异步工具实现**（ADR 0026） | grill 完成，进入实现 |
| 3 | 存档/读档配套调整（阻塞执行表、工具重试机制） | ADR 0026 实现 + ADR 0025 归档机制 |
| 4 | **App 层封装 + 层级配置管理实现**（ADR 0029） | grill 完成，进入实现 |
| 5 | Role 切换机制重设计（RoleSwitchSystem） | RoleModule 可替换机制就绪 |
| ~~6~~ | ~~**归档/读档/唤醒机制**（grill 完成，ADR 0025）~~ | ~~已完成~~ |
| 7 | 工具可见性系统迁移 | ToolRegistryModule 就绪 |
| 7 | ~~**grill 模式 / 任务知识库**（ADR 0028 / ADR 0035）~~ | **已完成**（2026-07-19）：grill 模式完整迁移到委托后端体系，ADR 0035 |
| 8 | **LPP 后续 grill**（3 次） | 宏观 grill 完成后填充具体决策 |

> **LPP Grill 进度**：~~Grill 1 后端基础设施重构~~（已完成 2026-07-22）-> ~~Grill 2 LPP 主体设计~~（已完成 2026-07-22）-> Grill 3 委托类型与 Role 拆分+集成适配

### 持久化断点

- ~~**DataFlow Channel 持久化兼容**~~：已解决（ADR 0025）——运行时对象（Channel/BroadcastBlock/CTS）由持有模块代理序列化（内部记录类型嵌套），读档时模块重建运行时对象。
- ~~**存档/读档/唤醒子 Agent**~~：已解决（ADR 0025）——完整归档/读档/唤醒机制设计完成：序列化接口 IArchiveSerializable、ArchiveModule 框架模块、存档 ID（AgentID+版本号）、归档/销毁分离、归档原因（运行时中断/完成汇报）、递归归档/读档、汇报后归档（替代 Destroy）、读档恢复 RestoreDelegationAsync、唤醒 LoadAgentArchive（replace/inject）、Agent.Id 读档注入、IArchiveStore 存储抽象。15 个架构决策，8 个否决替代方案。
- ~~**阻塞执行表与工具重试机制**~~（ADR 0026 引入，已解决 ADR 0027）：(1) 阻塞执行表替换等待层表——存档/读档时记录"哪些 layer 是阻塞的"，读档时只重试阻塞执行表里的工具，不在表里的（异步 layer）自行重试不参与流程管理；(2) pending 工具存档——已有 final result 的工具作为一般对话记录存储，pending 工具存档时抛弃中止后端 + 直接存档，读档时检测到 pending 就重试（使用工具记录重试）；(3) 工具重试机制——为工具手动声明重试方法（同时服务错误重试和读档重试），工具基类提供默认实现，部分工具（如 SubmitDelegation）自行实现；(4) SubmitDelegation 不能直接重试——委托工具的读档恢复走 RestoreDelegationAsync 路径，不适用通用重试。

### UI 断点（Avalonia 桥接层，详见 ADR 0033）

| # | 断点 | 说明 |
|---|------|------|
| BP1 | 多 agent 委托树子节点实时展示 | 左栏 TreeView 骨架仅主 agent 根节点。需从 `SubAgentBackendModule.ChildAgentId` 推导父子关系 |
| BP2 | 编辑 UI 实际修改能力 | `GenericEditStrategy` 当前只读，需表单控件 + 应用按钮 + `ApplySnapshot` 写回 |
| BP3 | 编辑并发安全 | 编辑期间暂停 agent 流程，尚未实现 |
| BP4 | 定制编辑策略 | 为 `ConversationModule` 等复合容器注册定制 `IEditStrategy` |
| BP5 | 归档列表 UI | 左栏底部折叠区列存档列表，支持新建/读档主 agent |
| BP6 | 流式增量渲染 | 当前简化：流式完成后整体追加，非增量 |
| BP7 | agent 切换时加载历史 | 当前切换 agent 时清空 Items，需拉 `ConversationModule.Entries` 重建 |
| BP8 | 内核单元测试 | `AgentRegistered`/`AgentUnregistered` 事件 + `EditSnapshotWriter`/`Reader` 往返 |
| BP9 | 视觉精修 | 工具调用卡片折叠/色标、思考块暗色、流式光标动画 |
| BP10 | 编辑策略注册表挂载与序列化 | 初始化时注册定制策略 + 策略配置持久化 |

## 与原项目的关系

- 新架构代码使用 `Orange.Ams` 命名空间，位于 `Ams/src/` 目录下
- 旧代码保持原命名空间和位置不变，文档在仓库根 `docs/` 和 `CONTEXT-MAP.md`
- 渐进式共存迁移，详见 `adr/0005-渐进式共存迁移.md`（已由 ADR 0013 修订为独立项目）
- 旧架构文档保留作为历史参考和迁移依据，不编辑旧文档

## 文档迁移说明

旧 Orange 文档（`docs/` 和 `src/Orange/`）已按三类迁移到 AMS：

1. **无技术依赖的业务决策** → `future-guidance.md`（直接搬运，作为未来功能指引）
2. **有技术依赖但未来可能利用** → `tech-dependencies-pending.md`（引用旧文档具体位置）
3. **与 AMS 设计冲突的变更点** → `refactoring-changes.md`（记录变更点+理由，作为重构记录）

旧文档保持原样不动，AMS 文档通过引用方式关联。
