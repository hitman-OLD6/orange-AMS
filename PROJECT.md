# 项目概述、现状和规划

## 项目目标

Orange.Ams 是自研的 **Agent 运行时框架**（Agent-Module-System 三层架构，简称 AMS），从旧 Orange 项目渐进式重构而来（ADR 0013 独立为项目）。核心目标：

- 构建可运行、可扩展、可归档恢复的多 Agent 协作框架：Agent 生命周期、上下文构建管线、工具体系、AI 服务机制、事件驱动流程、委托-汇报协作、询问-解答协议、存档/读档/唤醒
- 提供 Avalonia 桌面宿主（三栏信息架构 UI）与命令行桥接，作为框架的图形化/交互式入口
- 建立"引擎 + 版本"双层架构：引擎承载框架底层逻辑，版本 = 重量级资产包（提示词片段、定义、schema、业务工具），支持热插拔分发
- 形成提示词优化闭环：反思机制 + skill 体系（工作区 `.ams/skills/`），固定流程沉淀为 skill 复用

## 技术栈

- **.NET 10 / C#**（net10.0，Nullable enable，ImplicitUsings）
- **Avalonia 12.1.0** 桌面 UI（Fluent 主题）
- **MCP**（ModelContextProtocol 1.4.1）+ 自研 MCP 服务器（`mcp-servers/screen-ops`：截屏/键盘/鼠标/窗口操作）
- **Microsoft.CodeAnalysis.CSharp 5.6.0**：动态工具 `.csx` 编译（ToolCreator / ScriptToolLoader）
- 文档解析：PdfPig / ClosedXML / CsvHelper / HtmlAgilityPack
- **AI 服务**：配置文件位于 `ai-services/`（DeepSeek、GLM-ark、Qwen-Vision 等多模型，支持流式与多模态）

## 项目结构

| 目录 | 说明 |
|------|------|
| `src/` | 核心框架 `Orange.Ams`：Agent/Module/System 三层、上下文构建、工具体系、AI 服务、核心流程、委托与交互、归档、编辑策略、Skill 体系、资产与版本（子目录含 `AiService`/`Bridges`/`Config`/`Context`/`Definitions`/`Editing`/`Mcp`/`Modules`/`Serialization`/`Skills`/`Systems`/`Tools`/`Assets`） |
| `app/` | 应用层 `Orange.Ams.App`：`OrangeApp` 框架运行时入口、层级配置管理、命令行桥接 |
| `ui/` | 桌面 UI `Orange.Ams.UI`（Avalonia）：三栏信息架构（左 agent 树 + 中混合日志流 + 右 Inspector）、编辑策略、Signals、Bridges |
| `tests/` | `Orange.Ams.Tests`（约 69 个测试文件）+ `Orange.Ams.CompressionIntegrationTests`（压缩集成测试） |
| `mcp-servers/` | MCP 服务器实现（`screen-ops` 屏幕操作） |
| `ai-services/` | AI 服务配置 JSON（模型端点/密钥/能力声明） |
| `playground/` | 控制台交互运行项目（可创建主 agent / LPP / 委托链实验） |
| `tools/` | 构建工具（`GenerateBuiltinVersion` 内置版本资产生成器） |
| `docs/` | 文档中心：`CONTEXT-MAP.md`（上下文地图）、`docs/adr/`（架构决策记录 0001-0039+）、实现计划、引擎与版本双层架构、任务知识库等 |
| `.ams/skills/` | 工作区 skill 库（如 `double-grill` 双阶段需求对齐技能） |

## 技术架构

- **三层基础**：Agent（生命周期单位/模块容器）、Module（数据容器 + 基础设施提供者）、System（附着模块的业务执行者）；模块五层分类：核心/框架/普通/桥接/后端，对应四条注册路径
- **上下文构建管线**：贡献者机制（`IContextContributor` / `IToolVisibilityContributor`），普通模块以贡献者身份注入上下文与工具可见性
- **工具体系**：`ToolFunction` 反射注册（`[ToolFunction]`），框架全局注册表 + `IToolProvider` 多源聚合（MCP / 动态工具包），可见性贡献者控制工具白名单
- **核心流程**：事件驱动 Flow（`AgentFlowModule` + `RunFlowSystem`），阻塞默认执行 + `async_exec` 异步标记（ADR 0026/0027），FlowEvent 体系 + TPL Dataflow 广播
- **委托与交互**：委托后端体系（`DelegationBackendModule`：SubAgent / Grill / InternalDelegation 三后端）、委托/汇报/后端/Role 四类框架级定义、询问-解答协议（SubmitInquiry/ReplyInquiry）、多阶段委托后端（阶段转换声明、循环项目规划者 LPP 五阶段循环）
- **存档/读档/归档/唤醒**：`ArchiveModule` + `ArchiveSystem`，Agent 三状态（Active/Idle/Archived），递归归档链，阻塞执行表 + 工具读档重试，唤醒 replace/inject 两种模式
- **grill 模式**：需求/实现双阶段对齐，任务知识库（TKB）持久化决策，委托绑定 ID 关联需求-实现文档
- **反思机制**：从任务归档生成反思 agent，切 ReflectorRole + 反思模式，审视并优化提示词片段（片段编辑工具链），skill 健全化/新建
- **引擎与版本双层架构**：定义类全面 POCO 化从 JSON 加载，提示词片段管理器（版本 X.X.X，草稿→定稿），资产包热插拔
- **多模态输入**：`IVisionCapable` / `IAudioCapable` 模态接口，两阶段上下文构建（占位 message + 模态注册表），服务选择模态过滤

## 当前进展

- 架构骨架与核心机制全部落地（ADR 0001-0039）：三层架构、上下文管线、自建工具体系（废弃 SK）、AI 服务三层、事件驱动流程、委托机制 6 阶段、归档/读档/唤醒、grill 模式迁移至委托后端体系（ADR 0035）、App 层封装 + 层级配置（ADR 0029）、Avalonia UI 桥接骨架（ADR 0033）
- 循环项目规划者（LPP）：宏观 grill + Grill 1（后端基础设施重构）+ Grill 2（LPP 主体设计）已完成并实现，Playground/UI 入口可用
- 多模态输入支持完成（图片/音频 → AI 服务）
- Tool 注册重构完成（2026-07-31）：`IToolProvider` 多源聚合，消除子 Agent 构造隐式依赖
- 引擎与版本双层架构全部完成（2026-08-05）：部分 1-6 实现验收 + P7 代码 review（2 Blocker/14 Major/16 Minor/15 Nit 全部修复）
- 反思机制 + skill 体系（扫描/编辑/反思工具）已实现并有测试覆盖；压缩机制（迁移 + 集成测试）、文件历史/文件操作模块（FileHistory / FileOperation）存在测试覆盖
- 测试基线：3 项目编译 0 警告 0 错误，全量测试数百个（含 12 个预存失败与具体模块相关，非全绿基线需以实际运行为准）


## 协作规范

- 术语以 `src/CONTEXT.md` 及子领域 CONTEXT 文件（术语表）为准，决策记录在 `docs/adr/`
- 用户提出代码编辑/需求类任务时，必须先用 `double-grill` skill 对齐需求与实现路径（见 COMMUNICATION 文档）
- 文档体系：CONTEXT 术语表 + ADR 决策记录 + 实现计划（grill 对齐版）三层配套
