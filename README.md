# Orange.Ams

自研 Agent 运行时框架（Agent-Module-System 三层架构，简称 AMS），从旧 Orange 项目渐进式重构而来。

## 简介

Orange.Ams 是一个面向多 Agent 协作的 .NET Agent 运行时框架。它以内核库（`Orange.Ams`）为底座，采用 **Agent / Module / System** 三层架构，提供上下文构建管线、事件驱动流程、委托-汇报协作、归档/读档/唤醒、反思与 Skill 技能体系、引擎与版本双层架构等机制，并支持 Avalonia 桌面 UI 宿主与 MCP 工具体系。

## 核心特性

- **三层架构（Agent-Module-System）**：Agent 为运行容器，Module 提供能力（框架模块 / 普通模块 / 桥接模块），System 附着于模块执行系统逻辑；框架级定义（Role / 委托 / 后端 / 汇报）经全局静态注册表管理。
- **上下文构建管线（IContextContributor）**：上下文由贡献者机制按优先度分阶段构建，支持片段密封与协议折叠，多模态条目经两阶段管线注入。
- **事件驱动 Flow**：Agent 核心流程由事件驱动（FlowSignal / FlowEvent 体系），工具调用默认阻塞执行，支持 async_exec 异步执行与 layer 级完成信号。
- **委托-汇报协作**：多 Agent 通过委托后端协作（SubmitDelegation / SubmitReport / ListDelegations / GetDelegationSchema），支持 **grill 需求对齐**（提问-解答式需求梳理）、**询问-解答协议**（SubmitInquiry）、循环项目规划者 **LPP**（五阶段开发循环：需求对齐 → 规划 → 执行 → 验收 → 善后）。
- **归档 / 读档 / 唤醒**：Agent 支持序列化归档（存档 ID = AgentID + 版本号）、读档恢复与 LoadAgentArchive 唤醒，委托链递归归档。
- **反思机制与 Skill 体系**：反思者角色（ReflectorRole）以反思模式优化提示词片段；Skill 技能系统支持文件夹/平铺两种形态，反思时可健全化或新建 Skill。
- **引擎与版本双层架构**：引擎 = UI + 框架底层 + 模块运行时 + 委托后端 + 机制必需工具；版本 = 一次一个的重量级资产包（提示词片段 / 定义 / schema / 业务工具），支持热插拔与提示词片段版本管理。
- **多模态输入**：支持图片、音频等多模态输入（IVisionCapable / IAudioCapable 模态接口、模态注册表与服务选择过滤）。
- **Avalonia 桌面 UI 宿主**：`Orange.Ams.UI` 提供三栏桌面界面（Agent 树 / 对话 / Inspector），支持编辑策略与归档查看。
- **MCP 工具体系**：基于 ModelContextProtocol 的 MCP 服务器连接与工具适配（McpConnectionModule / McpLoader），内置 screen-ops 屏幕操作示例；另有 .csx 动态工具包体系（元工具 CreateTool / ScriptToolLoader）。

## 技术栈

| 技术 | 用途 |
|------|------|
| .NET 10 / C#（net10.0） | 运行时与语言 |
| Avalonia 12.1.0 | 桌面 UI 宿主 |
| ModelContextProtocol 1.4.1 | MCP 工具体系 |
| Microsoft.CodeAnalysis.CSharp 5.6.0 | 动态 .csx 工具编译 |
| PdfPig / ClosedXML / CsvHelper / HtmlAgilityPack | 文档解析（PDF / Excel / CSV / HTML） |

## 项目结构

| 目录 | 说明 |
|------|------|
| `src/` | AMS 内核库（Orange.Ams）：Agent / Module / System、上下文构建管线、工具体系、AI 服务、委托与归档、MCP、资产与版本 |
| `app/` | App 层封装（Orange.Ams.App）：OrangeApp 运行时入口、层级配置管理、命令行桥接 |
| `ui/` | Avalonia 桌面 UI（Orange.Ams.UI）：三栏界面、编辑策略、归档查看器 |
| `tests/` | 单元测试与集成测试（Orange.Ams.Tests） |
| `mcp-servers/` | MCP 服务器示例（screen-ops：屏幕操作） |
| `ai-services/` | AI 服务配置（含 apiKey，真实配置不入库，模板见 `*.json.example`） |
| `playground/` | 控制台交互入口（Orange.Ams.Playground） |
| `tools/` | 开发辅助工具（GenerateBuiltinVersion 等） |
| `docs/` | 项目文档：上下文地图、架构决策记录（adr/）等 |

## 快速开始

### 构建

```bash
dotnet build Orange.Ams.csproj            # 内核库
dotnet build app/Orange.Ams.App.csproj    # App 层
dotnet build ui/Orange.Ams.UI.csproj      # 桌面 UI
dotnet build tests/Orange.Ams.Tests/Orange.Ams.Tests.csproj  # 测试
```

### 运行

控制台交互入口（Playground）：

```bash
dotnet run --project playground
# 选项：1 = Adapter Agent，2 = 读档，3 = LPP Agent，4 = UI 测试员
# 可选参数：--grill 启用 grill 模式，--smoke 冒烟测试
```

桌面 UI：

```bash
dotnet run --project ui
```

### 测试

```bash
dotnet test tests/Orange.Ams.Tests/Orange.Ams.Tests.csproj
```

### 配置 AI 服务

复制 `ai-services/` 下的模板文件为真实配置并填入自己的 API Key：

```bash
cp ai-services/f-m-1.json.example ai-services/f-m-1.json
# 编辑 ai-services/f-m-1.json，将 apiKey 替换为你的 Key（sk- 或 ark- 开头）
```

> 注意：`ai-services/**/*.json` 已被 .gitignore 排除，真实 Key 不会进入版本库。

## 文档导航

- `docs/CONTEXT-MAP.md`：上下文地图——项目文档总索引与当前实现状态
- `docs/adr/`：架构决策记录（ADR 0001 起，覆盖三层架构、上下文管线、委托机制、归档机制、UI 桥接等关键决策）
- `src/CONTEXT.md` 及各领域 `CONTEXT.md`：核心术语表（上下文构建、工具、AI 服务、流程、委托、归档、Grill、配置、资产等）
- `docs/MCP-SKILL-GUIDE.md`：MCP 插件与 Skill 技能系统部署指南

## License

MIT License，详见 [LICENSE](LICENSE)。
