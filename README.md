# Orange AMS — 面向生产环境的多智能体运行时框架

[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![UI: Avalonia](https://img.shields.io/badge/UI-Avalonia%2012-8B2FC9.svg)](https://avaloniaui.net/)

> **Orange AMS**（Agent-Module-System）是一个基于 .NET 10 构建的多智能体（Multi-Agent）运行时框架。
> 它以「模块化上下文」与「契约化协作」为设计基石，面向大型代码库与长程任务，为多智能体协作提供系统性、工程化的落地方案。
> 仓库同时包含核心运行时、Avalonia 桌面客户端、宿主应用、MCP 服务器、测试工程与可插拔资产生态。

> **Orange AMS** (Agent-Module-System) is a multi-agent runtime framework built on .NET 10.
> Grounded in *modular context* and *contractual collaboration*, it is designed for large-scale codebases and long-horizon
> tasks, delivering a systematic and engineering-grade approach to multi-agent orchestration.
> This repository hosts the core runtime, an Avalonia desktop client, a host application, MCP servers, test projects,
> and a pluggable asset ecosystem.

---

## 目录 / Table of Contents

1. [项目简介 / Project Introduction](#1-项目简介--project-introduction)
2. [核心概念与架构 / Core Concepts & Architecture](#2-核心概念与架构--core-concepts--architecture)
3. [功能特性 / Key Features](#3-功能特性--key-features)
4. [环境依赖 / Requirements & Dependencies](#4-环境依赖--requirements--dependencies)
5. [安装与部署 / Installation & Setup](#5-安装与部署--installation--setup)
6. [使用说明 / Usage Guide](#6-使用说明--usage-guide)
7. [目录结构 / Repository Layout](#7-目录结构--repository-layout)
8. [测试 / Testing](#8-测试--testing)
9. [贡献指南 / Contributing](#9-贡献指南--contributing)
10. [许可证 / License](#10-许可证--license)

---

## 1. 项目简介 / Project Introduction

### 中文

单个智能体（Single-Agent）在其生命周期内共享同一份静态上下文——对话历史、中间结果与工具返回值全部驻留于上下文窗口。当面对大型代码库与长程任务时，该范式存在结构性矛盾：信息读取不足会导致产出重复代码或失效代码；信息读取过量则会逼近上下文窗口容量上限，抬高延迟与开销，并加剧智能体注意力涣散与交接成本。业界通行的多智能体方案通过拆分任务与上下文窗口缓解该矛盾，但随之引入三个新问题：**任务一致性差**（需求偏差沿子智能体链逐级放大）、**幻觉污染**（子智能体错误地汇报成功，污染父智能体决策）、**责任推卸**（父子智能体之间无人对最终结果负责）。

Orange AMS 旨在从框架层面系统性解决上述问题。它不依赖额外的提示词纪律，而是通过**结构性的架构机制**约束多智能体协作：委托与汇报构成父子智能体之间仅有的双信道；需求对齐（Grill）在下发端消除解读偏差；验收机制在交付端形成闭环。框架同时提供文件窗口、归档读档、分布式记忆、角色抽象、AI 服务抽象与动态工具体系等基础设施，使智能体系统在可控性、稳定性与成本之间获得可工程化的平衡。

本项目为开源的生产级多智能体运行时，核心运行时以类库形式提供，可嵌入宿主程序、桌面客户端或自定义进程。

### English

A single agent shares one static context throughout its lifetime: conversation history, intermediate results, and tool
returns all reside within a single context window. When applied to large codebases and long-horizon tasks, this paradigm
suffers from a structural dilemma: reading too little context yields duplicated or dead code, while reading too much
pushes against the context-window ceiling, raising latency and cost while degrading attention and hand-over quality.
Mainstream multi-agent approaches mitigate the dilemma by splitting tasks and context windows, but introduce three new
problems: **weak task consistency** (requirement drift amplifies along the sub-agent chain), **hallucination pollution**
(a sub-agent falsely reports success and misleads its parent), and **responsibility diffusion** (no single agent is
accountable for the final outcome).

Orange AMS is designed to resolve these problems at the framework level. Instead of relying on prompt discipline, it
constrains multi-agent collaboration through *structural mechanisms*: delegation and report form the only dual channel
between a parent agent and its children; *Grill alignment* eliminates interpretation drift at the dispatching end; and an
*acceptance* mechanism closes the loop at the delivery end. On top of that, the framework provides a file window,
archive/restore, distributed memory, role abstraction, AI service abstraction, and a dynamic tool system, making agent
systems engineering-manageable in terms of controllability, reliability, and cost.

Orange AMS is an open-source, production-oriented multi-agent runtime. The core is distributed as a class library that
can be embedded into host applications, desktop clients, or custom processes.

---

## 2. 核心概念与架构 / Core Concepts & Architecture

### 中文

Orange AMS 的核心运行时遵循 **Agent–Module–System 三层架构**：

- **Agent（智能体）**：由框架维护的活动实体，持有角色（Role）、消息历史与可调用的工具集合，是任务执行与协作的基本单位。
- **Module（模块）**：能力单元。每个模块负责一类横切关注点——对话管理、上下文构建、工具注册、委托处理、文件窗口、压缩、归档、反思、多模态上下文等。模块持有可独立序列化/反序列化的状态，这是归档读档与临时智能体克隆的物理基础。
- **System（系统）**：无状态或轻状态的流程编排层，负责把多个模块组织为可复用流程（例如上下文构建管线、AI 服务选择、委托后端编排）。

上下文并非单一静态缓冲区，而是由**上下文构建管线（Context Building Pipeline）**按模块装配：系统提示词、角色指令、消息、中间产物与工具返回按需组合；模块化存储使任意片段可被加载、卸载或密封，避免无关信息在每一轮循环中重复驻留。

多智能体协作遵循**委托树（Delegation Tree）**模型：以主智能体为根、子智能体为分支，子智能体可继续生成子智能体。框架通过三类机制保证委托树收敛到任务本身：

| 环节 | 机制 | 作用 |
| ---- | ---- | ---- |
| 下发端 | Grill 需求对齐 | 在执行前把原始委托交换为文档契约，消除解读偏差 |
| 过程端 | 委托 / 汇报对（Delegation–Report） | 双信道契约，约束父子智能体的唯一通讯途径 |
| 交付端 | 验收（Acceptance） | 对照契约验收产物，通过方允许提交汇报 |

### English

The Orange AMS runtime follows an **Agent–Module–System** three-layer architecture:

- **Agent**: an active entity maintained by the framework. It holds a Role, message history, and an available tool set,
  serving as the basic unit of execution and collaboration.
- **Module**: a capability unit. Each module owns one cross-cutting concern — conversation management, context building,
  tool registration, delegation handling, file windows, compression, archiving, reflection, multimodal context, and so on.
  Module state can be serialized/deserialized independently, which is the physical foundation of archive/restore and
  temporary-agent cloning.
- **System**: a flow-orchestration layer that is stateless (or lightly stateful). It composes modules into reusable
  workflows, such as the context building pipeline, AI service selection, and delegation backend orchestration.

Context is not a single static buffer. It is assembled by the **Context Building Pipeline** per module: system prompts,
role instructions, messages, intermediate results, and tool returns are combined on demand. Modular storage allows any
fragment to be loaded, unloaded, or sealed, preventing irrelevant information from repeatedly occupying every agent loop.

Multi-agent collaboration follows a **Delegation Tree** model: the main agent is the root, sub-agents are branches, and a
sub-agent may itself spawn further sub-agents. Three mechanisms keep the tree converged on the actual task:

| Stage | Mechanism | Purpose |
| ----- | --------- | ------- |
| Dispatching | Grill alignment | Exchange a raw delegation into a document contract before execution; remove interpretation drift |
| Process | Delegation–Report pair | A dual-channel contract that is the *only* communication path between parent and child |
| Delivery | Acceptance | Review the artifact against the contract; a report is allowed only after acceptance |

---

## 3. 功能特性 / Key Features

### 中文

1. **模块化上下文与管线化构建**：上下文按 Module→Message→Fragment 组织，可加载、卸载与密封；动态提示词与片段窗口按需注入，降低常驻 token 占用。
2. **原生多智能体与「委托–汇报」契约机制**：生成子智能体被建模为一次受控的工具调用——提交委托（Submit Delegation）。每个委托类型对应一份 JSON Schema 表单（必填字段、绑定角色与汇报 Schema），并映射到一份汇报（Report）。父子之间不存在自由对话信道，父智能体所见仅为一个委托与一份汇报，从结构上杜绝上下文互相污染。
3. **Grill 需求对齐**：委托可声明启用 Grill。子智能体不直接执行，而是以对齐者角色与「临时父智能体」（父智能体的克隆）开展结构化问答；对齐结论沉淀为《需求文档》与全局术语表（CONTEXT）。对齐完成后，问答历史被隔离，实现阶段仅能读到契约与必要文本，从根因上阻断需求偏差的逐级放大。
4. **验收闭环**：子智能体自认完成时进入验收环节，由只读克隆验收者对照契约逐条核验，判定「打回重做」或「提交汇报」。失败路径使用通用汇报（Failure / Impossible / CapabilityGap），避免虚假成功污染父智能体决策。
5. **文件窗口（File Window）**：文件读取不再是一次性的工具返回值快照，而是独立模块在每次请求前从磁盘拉取最新内容并注入上下文；文件窗口可随任务阶段主动关闭、释放上下文容量，显著减少陈旧快照导致的编辑失败与重复读取开销。
6. **归档 / 读档与分布式记忆**：系统支持冷中止归档，将当前全部智能体状态序列化为 JSON；恢复时按需读档并重建委托链。已休眠的子智能体可被「唤醒」并注入需求变更，变更沿读档链路由到真正负责该任务的智能体，使需求变更从「全量重跑」变为精准增量更新。各智能体独立持久化，记忆分布承载、持续累积；配合「压缩者角色」的条目级压缩与反思清理，形成「上下文即记忆库」的长期资产。
7. **角色抽象与按需加载**：角色（Role）把系统提示词、工具白名单与可发起的委托类型打包为可复用单元。多个角色可协作完成同一任务（如规划、执行、验证、评审各司其职），每个智能体仅加载自身角色提示词——执行者无法预知审查者的标准，实现结构性的信息隔离而非软性「禁止偷看」；工具与委托权限亦随角色单独裁定，形成安全边界。
8. **AI 服务抽象与服务池**：运行时扫描 `ai-services/` 目录内的 JSON 声明，将每个文件注册为一个 AI 服务并放入服务池；角色可声明服务选择函数（评分维度如 quality/cost），由框架择优调度。单个服务故障自动切换，消除单点风险；由于变化的仅是「选谁」而非整个提示词前缀，缓存命中率得以保持。
9. **动态工具体系**：工具以 C# 反射式声明（`ToolFunctionAttribute`）、程序集工具包、`.csx` 脚本工具（Roslyn 动态编译）与元工具（CreateTool）等方式装载；工具表按角色动态装配，并支持可见性/标签控制。
10. **MCP 集成**：内置 MCP 客户端能力（ModelContextProtocol）；仓库附带 Windows 屏幕操作服务器示例（截图、键鼠、窗口管理），可扩展接入任意 MCP 生态工具。
11. **Skill 与可插拔资产生态**：角色、委托表单与提示词均可声明为 JSON 资产（`src/Assets/BuiltinVersion/`），由生成器产出并以内嵌资源随库分发——文本即插件，可热插拔、可分享；仓库提供 DSH 委托体系插件（`dsh-plugins/dsh-delegation`）作为外部生态样例。
12. **多模态与文档上下文**：提供图像、音频上下文模块，以及 PDF、Excel、CSV、HTML 等文档解析能力（PdfPig / ClosedXML / CsvHelper / HtmlAgilityPack）。
13. **Avalonia 桌面客户端**：基于 Avalonia 12 的桌面 UI，通过信号通道与桥接层实时呈现会话与内部状态，便于调试与人工监督。

### English

1. **Modular context with a pipeline-based builder.** Context is organized as Module → Message → Fragment and can be
   loaded, unloaded, or sealed on demand; dynamic prompts and fragment windows reduce resident token usage.
2. **Native multi-agent support via the Delegation–Report contract.** Spawning a sub-agent is modeled as a controlled
   tool call — *Submit Delegation*. Every delegation type maps to a JSON-Schema form (required fields, bound Role, and a
   report schema) and to one corresponding Report. There is no free-form conversation channel between parent and child;
   the parent only ever sees one delegation and one report, structurally preventing context cross-contamination.
3. **Grill alignment.** A delegation may opt into Grill mode. Instead of executing directly, the sub-agent acts as an
   *aligner* and runs structured Q&A against a *temporary parent* (a clone of the real parent). The conclusions are
   distilled into a requirements document plus a global term glossary (CONTEXT). After alignment, the Q&A history is
   isolated: the implementation phase only sees the contract and the necessary text, cutting off requirement drift at
   its root.
4. **Acceptance loop.** When a sub-agent believes it has finished, a read-only cloned reviewer validates the artifact
   item by item against the contract and decides to *send back for rework* or *accept the report*. Failure paths use
   generic reports (Failure / Impossible / CapabilityGap), so fake successes never pollute parent decisions.
5. **File Window.** File content is no longer a one-shot tool-return snapshot. A dedicated module re-reads the latest
   state from disk before every request and injects it into the context; windows can be closed when a phase ends,
   releasing context capacity and avoiding stale-snapshot editing failures and redundant re-reads.
6. **Archive / restore and distributed memory.** The whole system can be cold-stopped and archived: all agent states are
   serialized to JSON and the delegation chain is rebuilt on restore. Dormant sub-agents can be *woken up* with a
   requirement change that is routed down the *restore chain* to the agent responsible for that task — turning every
   requirement change from a full re-run into a precise incremental update. Each agent persists independently, so memory
   is distributed and cumulative; combined with entry-level compression by a *compressor role* and reflective cleanup,
   the agent tree becomes a long-term asset — *context as a memory bank*.
7. **Role abstraction with on-demand loading.** A Role packages system prompts, tool whitelists, and delegatable
   delegation types into a reusable unit. Multiple roles can cooperate on one task (e.g., planning, execution,
   verification, review). Each agent loads only its own role prompts — an executor cannot foresee the reviewer's
   criteria — achieving *structural* information isolation rather than a soft "do not peek" rule. Tool and delegation
   permissions are likewise granted per role, forming explicit security boundaries.
8. **AI service abstraction with a service pool.** At startup the runtime scans `ai-services/` and registers one service
   per JSON declaration. Roles declare service-selection functions (scored on dimensions such as quality/cost), and the
   framework picks the best service per request. Failures fail over automatically, removing single points of failure;
   because only the *selection* changes (not the whole prompt prefix), cache hit rates stay healthy.
9. **Dynamic tool system.** Tools can be loaded as C# reflective declarations (`ToolFunctionAttribute`), assembly tool
   packages, `.csx` script tools (compiled on the fly with Roslyn), or meta-tools (CreateTool). The tool table is
   assembled per role, with tag/visibility control.
10. **MCP integration.** Built-in MCP client capability via ModelContextProtocol; the repo ships a Windows screen-ops
    MCP server example (screenshot, keyboard/mouse, window management) and can plug into any MCP ecosystem tool.
11. **Skill and pluggable asset ecosystem.** Roles, delegation forms, and prompts can be declared as JSON assets under
    `src/Assets/BuiltinVersion/`, generated and shipped as embedded resources — *text as a plugin*, hot-swappable and
    shareable. A DSH delegation plugin (`dsh-plugins/dsh-delegation`) is included as an external-ecosystem example.
12. **Multimodal & document context.** Image and audio context modules, plus PDF / Excel / CSV / HTML parsing
    (PdfPig, ClosedXML, CsvHelper, HtmlAgilityPack).
13. **Avalonia desktop client.** A desktop UI built on Avalonia 12 that renders sessions and internal state in real time
    through a signal channel and bridge layer, easing debugging and human supervision.

---

## 4. 环境依赖 / Requirements & Dependencies

### 中文

**运行时环境**

| 依赖 | 版本/说明 |
| ---- | --------- |
| .NET SDK | 10.0 或更高（核心类库目标框架 `net10.0`） |
| 操作系统 | 核心运行时跨平台（.NET 支持范围）；桌面客户端基于 Avalonia，已在 Windows 验证 |
| MCP 屏幕操作服务器 | `mcp-servers/screen-ops` 目标框架 `net10.0-windows`，依赖 Windows（输入模拟与屏幕捕获） |
| AI 服务 | 需准备一个或多个 AI 服务密钥（见「安装与部署」） |

**核心类库第三方包（`Orange.Ams.csproj`）**

| 包 | 用途 |
| ---- | ---- |
| Microsoft.CodeAnalysis.CSharp 5.x | `.csx` 脚本工具与元工具的动态编译 |
| ModelContextProtocol 1.4.x | MCP 客户端/服务器协议 |
| PdfPig / ClosedXML / CsvHelper / HtmlAgilityPack | PDF / Excel / CSV / HTML 文档上下文解析 |

**桌面客户端（`ui/Orange.Ams.UI.csproj`）**

Avalonia.Desktop、Avalonia.Skia、Avalonia.Themes.Fluent、Avalonia.Fonts.Inter（12.1.0）、Markdig。

### English

**Runtime environment**

| Dependency | Version / Note |
| ---------- | -------------- |
| .NET SDK | 10.0 or later (the core library targets `net10.0`) |
| OS | Core runtime is cross-platform (per .NET support); the desktop client is built on Avalonia and validated on Windows |
| MCP screen-ops server | `mcp-servers/screen-ops` targets `net10.0-windows` and depends on Windows APIs (input simulation & screen capture) |
| AI services | One or more AI service credentials are required (see Installation & Setup) |

**Core library packages (`Orange.Ams.csproj`)**

| Package | Purpose |
| ------- | ------- |
| Microsoft.CodeAnalysis.CSharp 5.x | On-the-fly compilation of `.csx` script tools and meta-tools |
| ModelContextProtocol 1.4.x | MCP client/server protocol |
| PdfPig / ClosedXML / CsvHelper / HtmlAgilityPack | PDF / Excel / CSV / HTML document-context parsing |

**Desktop client (`ui/Orange.Ams.UI.csproj`)**

Avalonia.Desktop, Avalonia.Skia, Avalonia.Themes.Fluent, Avalonia.Fonts.Inter (12.1.0), Markdig.

---

## 5. 安装与部署 / Installation & Setup

### 中文

**1. 获取源码**

```bash
git clone https://github.com/hitman-OLD6/orange-AMS.git
cd orange-AMS
```

**2. 配置 AI 服务**

框架从 `ai-services/` 目录读取服务声明（每个 JSON 文件对应一个服务）。仓库仅保留 `*.json.example` 模板（真实配置含密钥，依 `.gitignore` 约定不入库）。首次使用请复制模板并填入有效密钥：

```bash
# 以 bash / macOS / Linux 为例；Windows 使用 copy 命令亦可
cp ai-services/f-m-1.json.example ai-services/f-m-1.json
# 然后编辑 ai-services/f-m-1.json，将 apiKey 替换为你的密钥
```

服务声明的核心字段如下：

```json
{
  "serviceId": "ds-f-m-1",
  "provider": "deepseek",
  "quality": 6,
  "cost": 2,
  "apiKey": "sk-REPLACE_WITH_YOUR_API_KEY",
  "endpoint": "https://api.deepseek.com",
  "model": "deepseek-v4-flash",
  "enableThinking": true,
  "reasoningEffort": "max"
}
```

字段说明：`serviceId` 唯一标识；`provider`/`endpoint`/`model` 定位模型；`quality` 与 `cost` 为服务选择函数提供评分依据；`apiKey` 为访问凭据。内置 Provider 示例包括 DeepSeek、通义千问（Qwen）与火山方舟（Volcengine Ark），可参照 `src/AiService/Providers/` 扩展新 Provider。

**3. 构建与运行**

```bash
# 构建核心类库
dotnet build Orange.Ams.csproj

# 运行测试
dotnet test tests/Orange.Ams.Tests
dotnet test tests/Orange.Ams.CompressionIntegrationTests

# 运行交互式沙盒（示例宿主）
dotnet run --project playground/Orange.Ams.Playground.csproj

# 启动桌面客户端（Avalonia）
dotnet run --project ui/Orange.Ams.UI.csproj

# （可选）启动屏幕操作 MCP 服务器（stdio，供 MCP 客户端配置）
dotnet run --project mcp-servers/screen-ops/ScreenOpsServer.csproj
```

**4.（可选）重新生成内置资产**

`src/Assets/BuiltinVersion/` 中的内置角色/委托/提示资产由生成器产出并以嵌入资源随库分发。修改资产后需重新生成并构建：

```bash
dotnet run --project tools/GenerateBuiltinVersion/GenerateBuiltinVersion.csproj
dotnet build Orange.Ams.csproj
```

### English

**1. Get the source**

```bash
git clone https://github.com/hitman-OLD6/orange-AMS.git
cd orange-AMS
```

**2. Configure AI services**

The framework reads service declarations from `ai-services/` (one JSON file per service). The repository only keeps
`*.json.example` templates — real configurations contain credentials and are intentionally excluded (see `.gitignore`).
On first use, copy a template and fill in a valid key:

```bash
cp ai-services/f-m-1.json.example ai-services/f-m-1.json
# then edit ai-services/f-m-1.json and replace apiKey with your credential
```

Core fields of a service declaration:

```json
{
  "serviceId": "ds-f-m-1",
  "provider": "deepseek",
  "quality": 6,
  "cost": 2,
  "apiKey": "sk-REPLACE_WITH_YOUR_API_KEY",
  "endpoint": "https://api.deepseek.com",
  "model": "deepseek-v4-flash",
  "enableThinking": true,
  "reasoningEffort": "max"
}
```

`serviceId` uniquely identifies the service; `provider`/`endpoint`/`model` locate the model; `quality` and `cost` feed
service-selection scoring; `apiKey` is the access credential. Built-in providers include DeepSeek, Qwen, and Volcengine
Ark — new providers can be added under `src/AiService/Providers/`.

**3. Build and run**

```bash
# Build the core library
dotnet build Orange.Ams.csproj

# Run tests
dotnet test tests/Orange.Ams.Tests
dotnet test tests/Orange.Ams.CompressionIntegrationTests

# Run the interactive playground (sample host)
dotnet run --project playground/Orange.Ams.Playground.csproj

# Launch the desktop client (Avalonia)
dotnet run --project ui/Orange.Ams.UI.csproj

# (Optional) Start the screen-ops MCP server (stdio, for MCP client configuration)
dotnet run --project mcp-servers/screen-ops/ScreenOpsServer.csproj
```

**4. (Optional) Regenerate built-in assets**

Built-in roles/delegations/prompts under `src/Assets/BuiltinVersion/` are produced by the generator and shipped as
embedded resources. After editing assets, regenerate and rebuild:

```bash
dotnet run --project tools/GenerateBuiltinVersion/GenerateBuiltinVersion.csproj
dotnet build Orange.Ams.csproj
```

---

## 6. 使用说明 / Usage Guide

### 中文

**入口形态。** 本仓库提供三种运行形态：宿主应用（`app/Orange.Ams.App`，可编程嵌入）、桌面客户端（`ui/Orange.Ams.UI`，人工会话与监督）与交互式沙盒（`playground/`，快速验证）。三者均复用核心运行时 `Orange.Ams`。

**（1）基本会话。** 启动任一入口并配置好 AI 服务后，向主智能体描述任务。框架按角色装配提示词与工具；当任务规模超出单智能体上下文预算时，主智能体可提交委托（Submit Delegation），框架依委托表单生成子智能体并接管其生命周期。

**（2）启用需求对齐（Grill）。** 在委托中声明启用 Grill 后，子智能体先以对齐者身份澄清需求，父智能体侧由「临时父」作答；双方就需求与验收标准达成一致后，任务方进入实现阶段。对需求模糊或影响面较大的任务建议启用。

**（3）配置验收。** 子智能体完成实现后，系统会将其置于验收环节，由只读克隆验收者逐条核对契约。如需调整验收口径，应修订委托中的验收标准或需求文档后重新下发。

**（4）需求变更与读档。** 长程任务中途变更需求时，无需废弃已完成工作：框架可从归档中唤醒对应子智能体并沿读档链注入变更指令，由责任智能体完成增量修改。主智能体空闲时亦可将全系统归档，在后续会话中读档续跑。

**（5）扩展新能力。** 推荐路径为「先资产、后代码」：

1. 在 `src/Assets/BuiltinVersion/`（或 C# `Definitions`）中声明新**角色**：给定 persona、工具白名单与可发起的委托类型；
2. 声明新**委托表单**：描述任务语义、必填字段、绑定角色与对应汇报 Schema；
3. 在需要开放该能力的角色中引用该委托；
4. 运行 `tools/GenerateBuiltinVersion` 重新生成内嵌资产并构建；
5. 对更复杂的能力（如自定义后端、专用工具），参考 `docs/adr/` 中的既有决策（尤其委托后端、Grill、归档与工具装载相关记录）后在 `src/` 中实现。

**（6）外部集成。** MCP 客户端能力使主智能体可直接调用任意 MCP 服务器工具；如需向其他进程暴露屏幕操作能力，可运行 `mcp-servers/screen-ops` 并配置为受信任的 MCP 服务器。桌面客户端通过信号通道实时呈现会话与模块状态，便于观察委托树各节点进展。

**运行期配置（`orange-config.json`，可选）。** 在仓库根目录提供该文件可覆盖运行期默认值。常用字段：

| 字段 | 含义 |
| ---- | ---- |
| `workspaceRoot` / `amsRootDirectory` | 工作区根目录 |
| `enableStreaming` | 是否启用流式输出 |
| `defaultToolTimeout` / `defaultDelegationTimeout` | 工具与委托的默认超时（秒） |
| `enableGrillMode` / `enableFollowMode` | 全局默认是否启用 Grill 与追问模式 |
| `archiveStorePath` | 归档存储路径 |
| `assetRegistryPath` / `strictAssetMode` | 资产注册表路径与严格资产模式 |

### English

**Runtime flavors.** Three flavors share the same core runtime (`Orange.Ams`): the host application
(`app/Orange.Ams.App`, embeddable in code), the desktop client (`ui/Orange.Ams.UI`, human conversation & supervision),
and the interactive playground (`playground/`, for quick validation).

**(1) Basic sessions.** Launch any flavor with AI services configured, then describe the task to the main agent. The
framework assembles prompts and tools per Role. When a task exceeds a single agent's context budget, the main agent may
submit a Delegation; the framework instantiates the sub-agent from the delegation form and manages its lifecycle.

**(2) Enabling Grill alignment.** When a delegation declares Grill mode, the sub-agent first clarifies requirements as
an aligner while a *temporary parent* answers on behalf of the real parent. Implementation starts only after both sides
agree on requirements and acceptance criteria. We recommend Grill for vague or high-impact tasks.

**(3) Configuring acceptance.** After implementation, the sub-agent enters the acceptance phase: a read-only cloned
reviewer checks the artifact against the contract item by item. To change acceptance criteria, revise the acceptance
standard in the delegation or the requirements document and re-dispatch.

**(4) Requirement changes & restore chain.** Mid-task requirement changes do not discard completed work: the framework
can wake the responsible sub-agent from the archive and inject the change down the restore chain for an incremental
update. While the main agent is idle, the whole system can also be archived and resumed in a later session.

**(5) Extending capabilities.** The recommended path is "assets first, code second":

1. Declare a new **Role** under `src/Assets/BuiltinVersion/` (or as a C# `Definitions` entry): persona, tool whitelist,
   and delegatable delegation types;
2. Declare a new **delegation form**: task semantics, required fields, bound Role, and its Report schema;
3. Reference the delegation from the roles that should be allowed to use it;
4. Run `tools/GenerateBuiltinVersion` to regenerate embedded assets, then rebuild;
5. For deeper capabilities (custom backends, dedicated tools), review the related decisions in `docs/adr/`
   (delegation backend, Grill, archive, and tool loading in particular) and implement under `src/`.

**(6) External integration.** The MCP client lets the main agent call any MCP server tool. To expose screen-ops
capabilities to other processes, run `mcp-servers/screen-ops` and register it as a trusted MCP server. The desktop
client renders sessions and module state in real time via a signal channel, making every node of the delegation tree
observable.

**Runtime configuration (`orange-config.json`, optional).** Placing this file at the repository root overrides runtime
defaults. Common fields:

| Field | Meaning |
| ----- | ------- |
| `workspaceRoot` / `amsRootDirectory` | Workspace root directory |
| `enableStreaming` | Enable streaming output |
| `defaultToolTimeout` / `defaultDelegationTimeout` | Default tool / delegation timeouts (seconds) |
| `enableGrillMode` / `enableFollowMode` | Global defaults for Grill and follow-up modes |
| `archiveStorePath` | Archive storage path |
| `assetRegistryPath` / `strictAssetMode` | Asset-registry path and strict-asset mode |

---

## 7. 目录结构 / Repository Layout

### 中文

```text
orange-AMS/
├── Orange.Ams.csproj              # 核心类库工程（net10.0）
├── LICENSE                        # MIT 许可证
├── orange-config.json             # 运行期配置样例（可选）
├── src/                           # 核心框架源码
│   ├── Agent.cs / AgentBuilder.cs # 智能体容器与构建
│   ├── Modules/                   # 模块层：对话、上下文、委托、Grill、验收、文件窗口、
│   │                              #   压缩、归档、记忆、反思、角色、工具注册等能力单元
│   ├── Systems/                   # 系统层：上下文构建管线、AI 服务选择、委托后端、流控等编排
│   ├── Tools/                     # 工具体系：反射式装载、.csx 脚本工具、程序集工具包、
│   │                              #   元工具、可见性与标签控制
│   ├── Definitions/               # 内置定义：角色、委托、汇报、后端（含 JSON Schema 构建）
│   ├── Assets/BuiltinVersion/     # 内置资产（JSON）：角色 / 委托 / 提示词 / 清单（嵌入资源分发）
│   ├── AiService/                 # AI 服务抽象：管理器、选择与 Providers（DeepSeek/Qwen/火山方舟）
│   ├── Mcp/                       # MCP 客户端能力
│   ├── Skills/                    # Skill 扫描、注册与装载
│   ├── Context/ Config/ Steps/    # 上下文协议、配置、流程步骤
│   ├── Serialization/ Editing/    # 序列化、文件编辑与文件历史
│   └── CONTEXT*.md                # 领域术语表（委托、Grill、配置等）
├── app/                           # 宿主应用（Orange.Ams.App，可编程嵌入）
├── ui/                            # Avalonia 桌面客户端（Orange.Ams.UI）
├── playground/                    # 交互式沙盒与实验工程（含 wc 工具测试工程）
├── tests/                         # 测试：Orange.Ams.Tests、Orange.Ams.CompressionIntegrationTests
├── tools/GenerateBuiltinVersion/  # 内置资产生成器（产出 Assets/BuiltinVersion）
├── mcp-servers/screen-ops/        # 屏幕操作 MCP 服务器（Windows）
├── dsh-plugins/dsh-delegation/    # DSH 委托体系插件（JS，外部生态示例）
├── ai-services/                   # AI 服务配置目录（本地密钥不入库；*.example 模板保留）
├── docs/                          # 文档：docs/adr/ 架构决策记录、CONTEXT-MAP、MCP-SKILL-GUIDE 等
└── README.md                      # 本文档
```

> 约定：`ai-services/**/*.json`、`ui/ai-services/**/*.json`（真实密钥）、构建产物（`bin/`、`obj/`）、内部工作区
> （`.ams-docs/`、`.ams/`）与个人草稿不入库；`*.json.example` 模板与 `docs/adr/` 保留。详见 `.gitignore`。

### English

```text
orange-AMS/
├── Orange.Ams.csproj              # Core library project (net10.0)
├── LICENSE                        # MIT license
├── orange-config.json             # Optional runtime-config sample
├── src/                           # Core framework source
│   ├── Agent.cs / AgentBuilder.cs # Agent container and builder
│   ├── Modules/                   # Module layer: conversation, context, delegation, Grill,
│   │                              #   acceptance, file window, compression, archive, memory,
│   │                              #   reflection, Role, tool registration, etc.
│   ├── Systems/                   # System layer: context pipeline, AI service selection,
│   │                              #   delegation backends, flow control, etc.
│   ├── Tools/                     # Tool system: reflective loading, .csx script tools,
│   │                              #   assembly tool packages, meta-tools, visibility/tags
│   ├── Definitions/               # Built-in definitions: Roles, delegations, reports,
│   │                              #   backends (incl. JSON-Schema building)
│   ├── Assets/BuiltinVersion/     # Built-in JSON assets: roles/delegations/prompts/manifest
│   ├── AiService/                 # AI service abstraction: manager, selection, Providers
│   ├── Mcp/                       # MCP client capability
│   ├── Skills/                    # Skill scanning, registry and loading
│   ├── Context/ Config/ Steps/    # Context protocol, configuration, flow steps
│   ├── Serialization/ Editing/    # Serialization, file editing and file history
│   └── CONTEXT*.md                # Domain glossaries (delegation, Grill, configuration…)
├── app/                           # Host application (Orange.Ams.App, embeddable)
├── ui/                            # Avalonia desktop client (Orange.Ams.UI)
├── playground/                    # Interactive playground & experiment projects (incl. wc tool testbed)
├── tests/                         # Tests: Orange.Ams.Tests, Orange.Ams.CompressionIntegrationTests
├── tools/GenerateBuiltinVersion/  # Built-in asset generator (produces Assets/BuiltinVersion)
├── mcp-servers/screen-ops/        # Screen-ops MCP server (Windows)
├── dsh-plugins/dsh-delegation/    # DSH delegation plugin (JS; external ecosystem example)
├── ai-services/                   # AI service config directory (keys stay local; *.example kept)
├── docs/                          # Docs: docs/adr/ architecture decisions, CONTEXT-MAP, MCP-SKILL-GUIDE…
└── README.md                      # This file
```

> Conventions: real credentials (`ai-services/**/*.json`, `ui/ai-services/**/*.json`), build outputs (`bin/`, `obj/`),
> internal workspaces (`.ams-docs/`, `.ams/`), and personal drafts are excluded from version control; `*.json.example`
> templates and `docs/adr/` are kept. See `.gitignore`.

---

## 8. 测试 / Testing

### 中文

仓库包含两套测试工程，均使用 .NET 内置测试框架（`dotnet test` 可直接运行）：

| 工程 | 覆盖范围 |
| ---- | -------- |
| `tests/Orange.Ams.Tests` | 核心机制单元测试：工具执行、委托/汇报、Grill、文件窗口、归档读档、序列化、模块生命周期等 |
| `tests/Orange.Ams.CompressionIntegrationTests` | 上下文压缩与反思清理的集成测试 |

运行全部测试：

```bash
dotnet test Orange.Ams.csproj
dotnet test tests/Orange.Ams.Tests
dotnet test tests/Orange.Ams.CompressionIntegrationTests
```

> 说明：部分测试依赖 AI 服务可达性，离线环境下相关用例可能被跳过或标注跳过，请以具体测试输出为准。

### English

Two test projects ship with the repository, both runnable via the .NET built-in test framework:

| Project | Coverage |
| ------- | -------- |
| `tests/Orange.Ams.Tests` | Core unit tests: tool execution, delegation/report, Grill, file window, archive/restore, serialization, module lifecycle, etc. |
| `tests/Orange.Ams.CompressionIntegrationTests` | Integration tests for context compression and reflective cleanup |

Run all tests:

```bash
dotnet test Orange.Ams.csproj
dotnet test tests/Orange.Ams.Tests
dotnet test tests/Orange.Ams.CompressionIntegrationTests
```

> Note: some tests depend on AI service reachability and may be skipped in offline environments; refer to the concrete
> test output.

---

## 9. 贡献指南 / Contributing

### 中文

欢迎以 Issue、Pull Request 或设计讨论的方式参与贡献。为使协作可维护，请遵守以下约定：

1. **架构决策先行（ADR）**：任何影响架构或关键机制的变更，请先在 `docs/adr/` 新增决策记录（编号顺延，如 `0043-…`），说明背景、决策与后果，再进入实现。
2. **术语一致性**：本项目的领域术语（委托、汇报、角色、Grill、验收、文件窗口、读档等）有严格定义，请查阅 `docs/CONTEXT-MAP.md` 与 `src/CONTEXT*.md` 术语表；修改语义时须同步更新相关术语表，避免同名异义。
3. **代码风格**：C# 代码遵循工程内既有风格（`Nullable`、`ImplicitUsings` 已启用）；新工具请优先使用声明式/反射式或脚本装载，避免直接耦合核心流程。
4. **测试要求**：提交前请确保 `dotnet build Orange.Ams.csproj` 通过，并为新机制补充测试（单元测试优先）。运行测试命令见「测试」一节。
5. **文档同步**：改动用户可见行为（配置、资产、CLI/UI 入口）时，同步更新本文档与相关指南（`docs/MCP-SKILL-GUIDE.md` 等）。
6. **仓库卫生**：请勿提交真实密钥、构建产物与个人草稿；AI 服务配置仅允许以 `*.example` 模板形式提交。提交信息建议中英双语或英文，说明动机与影响面。
7. **开发流程**：Fork 后基于 `main` 新建特性分支，完成后提交 Pull Request；较大的重构或机制改动请先在 Issue 中提出设计并与维护者对齐。

### English

Contributions via issues, pull requests, or design discussions are welcome. To keep the project maintainable, please
follow these conventions:

1. **ADR first.** For any change that affects architecture or core mechanisms, add a decision record under `docs/adr/`
   first (increment the number, e.g. `0043-…`), stating context, decision, and consequences — then implement.
2. **Terminology consistency.** Domain terms (delegation, report, Role, Grill, acceptance, file window, restore chain,
   etc.) have strict definitions. Consult the glossaries in `docs/CONTEXT-MAP.md` and `src/CONTEXT*.md`; when semantics
   change, update the corresponding glossaries to avoid homonyms.
3. **Code style.** Follow existing C# conventions (`Nullable` and `ImplicitUsings` are enabled). Prefer declarative,
   reflection-based, or script-based tool loading over hard-wiring into core flows.
4. **Testing.** Ensure `dotnet build Orange.Ams.csproj` passes and add tests for new mechanisms (unit tests first)
   before submitting. See the Testing section for commands.
5. **Documentation sync.** When user-visible behavior changes (configuration, assets, CLI/UI entry points), update this
   README and the relevant guides (e.g. `docs/MCP-SKILL-GUIDE.md`) accordingly.
6. **Repo hygiene.** Never commit real credentials, build outputs, or personal drafts; AI service configurations may be
   committed only as `*.example` templates. Prefer English or bilingual commit messages stating motivation and impact.
7. **Workflow.** Fork the repository, create a feature branch from `main`, and open a pull request when done. For major
   refactors or mechanism changes, open an issue to align on the design with the maintainers first.

---

## 10. 许可证 / License

### 中文

本项目以 [MIT 许可证](LICENSE) 发布。版权所有 © 2026 Orange.Ams 贡献者。使用、复制、修改、合并、出版、分发、再许可及/或销售本软件副本均被允许，前提是保留上述版权声明与许可声明。软件按「现状」提供，不附带任何明示或默示的担保。

### English

This project is released under the [MIT License](LICENSE). Copyright © 2026 Orange.Ams contributors. Permission is hereby
granted, free of charge, to any person obtaining a copy of this software, to deal in the Software without restriction,
including the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies. The Software is
provided "AS IS", without warranty of any kind, express or implied.
