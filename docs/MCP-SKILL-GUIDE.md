# MCP 插件与 Skill 技能系统部署指南

本文档描述如何在 AMS 框架中部署和使用 MCP（Model Context Protocol）插件与 Skill 技能系统。

## 目录

1. [概述](#概述)
2. [两种使用范式](#两种使用范式)
3. [MCP 插件部署](#mcp-插件部署)
4. [Skill 技能部署](#skill-技能部署)
5. [AssistedDelivery 委托](#assisteddelivery-委托)
6. [Role 白名单配置](#role-白名单配置)
7. [常见问题](#常见问题)

---

## 概述

MCP 插件和 Skill 技能各提供两种使用方式：

| 范式 | MCP | Skill | 适合场景 |
|------|-----|-------|---------|
| **直接加载** | `LoadMcpServer` / `UnloadMcpServer` 工具 | `ReadSkill` / `CloseSkill` 工具 | 小任务，Agent 自己动手 |
| **委托加载** | `AssistedDelivery` 委托类型 | `AssistedDelivery` 委托类型 | 独立大型任务，子 Agent 预装 |

**使用准则**：只有在需要完成独立大型任务时才用委托，小修改自己来。

---

## 两种使用范式

### 直接加载范式

Agent 通过工具自行加载 MCP/Skill 到自身，适合轻量任务：

```
Agent → LoadMcpServer("filesystem")  → MCP 工具注册到当前 Agent 的 ToolRegistryModule
Agent → ReadSkill("git-workflow")    → Skill 全文注入上下文
Agent → [使用 MCP 工具 + Skill 知识完成任务]
Agent → CloseSkill("git-workflow")   → 关闭 Skill
Agent → UnloadMcpServer("filesystem") → 清理 MCP 工具和连接
```

### 委托加载范式

Agent 提交 `AssistedDelivery` 委托 → 后端创建子 Agent 并预装 MCP/Skill → 子 Agent 完成 → 汇报：

```
父 Agent → SubmitDelegation(
    delegationTypeId: "AssistedDelivery",
    delegationJson: {
        "Task": "实现 XXX 功能",
        "McpServerIds": ["filesystem"],
        "SkillIds": ["git-workflow", "code-review-checklist"]
    }
)

后台 → McpAssistedBackendSystem:
    1. 创建子 Agent（GeneralBusinessRole）
    2. 预装 MCP Server 工具
    3. 预装 Skill 内容到上下文
    4. 子 Agent 执行任务
    5. 子 Agent SubmitReport 汇报

父 Agent ← 汇报结果
```

---

## MCP 插件部署

### 前置条件

MCP C# SDK 已作为依赖添加到项目（`ModelContextProtocol` 1.4.1 NuGet 包）。

### 步骤 1：编写 MCP Server 配置

MCP Server 连接支持两种传输方式：

**Stdio 传输**（通过命令行启动 MCP Server 进程）：

```csharp
var config = new McpServerConfig
{
    ServerId = "filesystem",
    Name = "Filesystem MCP Server",
    Transport = McpTransport.Stdio,
    Command = "npx",
    Arguments = new[] { "-y", "@modelcontextprotocol/server-filesystem", "/path/to/allowed/dir" }
};
```

**HTTP 传输**（连接到远程 MCP Server）：

```csharp
var config = new McpServerConfig
{
    ServerId = "my-server",
    Name = "My HTTP MCP Server",
    Transport = McpTransport.Http,
    Url = "https://mcp.example.com/sse"
};
```

### 步骤 2：注册 MCP Server 到注册表

在 `OrangeApp.Initialize()` 中硬编码注册（当前阶段不支持 UI 动态配置）：

```csharp
// 在 OrangeApp 初始化时注册 MCP Server
McpServerRegistry.Register(new McpServerConfig
{
    ServerId = "filesystem",
    Name = "Filesystem MCP Server",
    Transport = McpTransport.Stdio,
    Command = "npx",
    Arguments = new[] { "-y", "@modelcontextprotocol/server-filesystem", "." }
});

McpServerRegistry.Register(new McpServerConfig
{
    ServerId = "github",
    Name = "GitHub MCP Server",
    Transport = McpTransport.Stdio,
    Command = "npx",
    Arguments = new[] { "-y", "@modelcontextprotocol/server-github" }
});
```

### 步骤 3：使用 MCP（直接加载）

Agent 在对话中调用工具：

```
Agent 调用: LoadMcpServer(serverId: "filesystem")

系统响应: {
    "success": true,
    "message": "MCP Server 'filesystem' 已加载，6 个工具可用",
    "tools": [
        { "name": "filesystem_read_file", "description": "Read the complete contents of a file..." },
        { "name": "filesystem_write_file", "description": "Create a new file or overwrite..." },
        ...
    ]
}

Agent 调用: filesystem_read_file(path: "src/config.json")
Agent 调用: filesystem_write_file(path: "src/output.txt", content: "...")

Agent 调用: UnloadMcpServer(serverId: "filesystem")
```

MCP 工具命名规则：`{serverId}_{toolName}`（如 `filesystem_read_file`），防冲突且可推断来源。

### 步骤 4：使用 MCP（委托加载）

见 [AssistedDelivery 委托](#assisteddelivery-委托) 章节。

### MCP 三大能力映射

| MCP 能力 | AMS 映射 | 使用方式 |
|----------|---------|---------|
| **Tools** | `McpToolAdapter` → `ToolFunction` | Agent 直接调用（`{serverId}_{toolName}`） |
| **Prompts** | `McpSkillEntry` → `SkillRegistry` | Agent 通过 `ReadSkill("{serverId}_{promptName}")` |
| **Resources** | `.ams/mcp-resources/{serverId}/` 目录文件 | Agent 通过 `OpenFileWindow` 读取 |

---

## Skill 技能部署

### 步骤 1：编写 Skill 文件

Skill 文件为 **Markdown 格式**，头部含 YAML front matter（`name`/`description` 即 agent 看到的技能名与描述）：

```markdown
---
name: Git 工作流指南
description: 标准 Git 分支管理和提交规范的 SOP
---

# Git 工作流

## 分支策略

- `main`：生产分支，只接受 PR 合并
- `develop`：开发分支

## 提交规范

使用 Conventional Commits 格式：

```

格式：`type(scope): description`

- feat: 新功能
- fix: 修复 bug
- docs: 文档变更

```

## 发布流程

1. 从 develop 创建 release 分支
2. 版本号 bump
3. 合并到 main 并打 tag
```

### 步骤 2：放置 Skill 文件（支持文件夹与平铺两种形态）

Skill 文件按三层目录存放，高优先级覆盖低优先级：

| 优先级 | 目录路径 | 用途 |
|--------|---------|------|
| **高** | `{workspace}/.ams/skills/` | 工作空间级，项目定制 |
| 中 | `~/.ams/skills/` | 用户级，个人积累 |
| **低** | `{app}/bundled/skills/` | 内置，框架自带 |

**形态 1：文件夹 skill（推荐，支持多文件）**——文件夹名即 skill 名，入口文档为 `SKILL.md`，可附带参考文档/脚本等资源文件：

```
.ams/skills/
├── git-workflow/
│   ├── SKILL.md          # 入口文档（front matter name/description + 正文）
│   ├── reference.md      # 辅助文档（不注册为 skill，经只读访问）
│   └── scripts/verify.sh # 非 md 资源（经只读访问）
└── code-review-checklist/
    └── SKILL.md
```

**形态 2：平铺 skill（兼容旧结构）**——`{skillId}.md` 直接放在 skills 根目录：

```
.ams/skills/
├── git-workflow.md
└── api-design-guidelines.md
```

**SkillId 规则**：
- 根目录平铺 `xxx.md` → skillId = `xxx`（文件名）
- 文件夹 `dir/SKILL.md` → skillId = `dir`（目录相对路径，可嵌套如 `a/b`）
- 平铺与文件夹撞名时（如 `git-workflow.md` 与 `git-workflow/SKILL.md` 并存）→ 平铺保持 `git-workflow`，文件夹改为 `git-workflow/SKILL`（完整相对路径）

### 步骤 3：Skill 自动发现

框架启动时自动启动 `SkillScanner` 后台轮询（30 秒间隔），先扫根目录平铺 md，再无限递归检测各目录的 `SKILL.md`，自动注册到 `SkillRegistry`。添加 Skill 后约 30 秒即可被 `ListSkills` 发现。

### 步骤 3.5：多文件 skill 的资源访问

skill 内容读取**唯一走 `ReadSkill`**（受控注入 document 区开头、按读取顺序排列；**禁止**用 `OpenFileWindow` 直接读 `.ams/skills`，防止对话历史中间读 skill 降低效率）。`ReadSkill` 可读 skill 文件夹内任意文件：注册条目用 skillId（如 `git-workflow`），辅助文件用相对路径（如 `git-workflow/reference`、`git-workflow/scripts/verify.py`）。`ListDirectory`/`SearchContent` 仅用于发现/定位（可列举/搜索，不注入正文）。写入仍拦截（仅 `CreateSkill`/`ReplaceInSkill`/`WriteSkill` 等 skill 工具专用放行）。`ListSkills`/`ReadSkill` 返回 `path` 字段（skill 文件相对工作区路径），便于定位同目录资源。

### 步骤 4：使用 Skill（直接加载）

```
Agent 调用: ListSkills()

系统响应: {
    "skillCount": 3,
    "skills": [
        { "skillId": "git-workflow", "name": "Git 工作流指南", "source": "file" },
        { "skillId": "code-review-checklist", "name": "代码审查检查清单", "source": "file" },
        { "skillId": "api-design-guidelines", "name": "API 设计指南", "source": "file" }
    ]
}

Agent 调用: ReadSkill(skillId: "git-workflow")

系统响应: { "success": true, "message": "Skill 'git-workflow' 已打开" }

// Skill 全文已注入上下文，Agent 可参照 SOP 工作

Agent 调用: CloseSkill(skillId: "git-workflow")
```

### 步骤 5：使用 Skill（委托加载）

见 [AssistedDelivery 委托](#assisteddelivery-委托) 章节。

---

## AssistedDelivery 委托

### 委托定义

`AssistedDelivery` 是预置的委托类型，与 `GenericDelivery` 并列：

| 属性 | 值 |
|------|-----|
| TypeId | `AssistedDelivery` |
| 分类 | 交付型（Delivery） |
| BackendId | `McpAssistedBackend` |
| 子 Agent Role | `GeneralBusinessRole` |

### 委托表单

```json
{
    "Task": "任务描述——需要子 Agent 完成的具体工作",
    "McpServerIds": ["filesystem"],
    "SkillIds": ["git-workflow", "code-review-checklist"]
}
```

`McpServerIds` 和 `SkillIds` 为可选字段。

### 使用示例

Agent 提交 `AssistedDelivery` 委托：

```
Agent 调用: ListDelegations()
// → 返回可用委托列表，包含 AssistedDelivery

Agent 调用: GetDelegationSchema(delegationTypeId: "AssistedDelivery")
// → 返回委托表单 schema

Agent 调用: SubmitDelegation(
    delegationTypeId: "AssistedDelivery",
    delegationJson: {
        "Task": "为项目添加一个新 API 端点 /users/{id}/profile，实现用户资料查询功能",
        "McpServerIds": ["filesystem"],
        "SkillIds": ["api-design-guidelines"]
    }
)
```

后台处理流程：

```
McpAssistedBackendSystem.ExecuteAsync:
  1. 解析委托 JSON → Task + McpServerIds + SkillIds
  2. 创建子 Agent（GeneralBusinessRole）
  3. 注入 DelegationModule（含预装描述提示词）
  4. 预装 MCP:
     - 连接 filesystem Server
     - 注册 filesystem_* 工具到子 Agent ToolRegistryModule
  5. 预装 Skill:
     - 创建 SkillModule("api-design-guidelines")
     - 注入上下文（子 Agent 看到 Skill 全文）
  6. 启动子 Agent 流程
  7. 子 Agent 执行任务（使用 MCP 工具 + Skill 知识）
  8. 子 Agent 调用 SubmitReport 汇报
  9. 父 Agent 收到汇报
```

---

## Role 白名单配置

### 必需的工具白名单

要让 Agent 能使用 MCP/Skill，需要在对应 Role 的 `AllowedToolNames` 中包含以下工具：

```csharp
// 直接加载范式所需工具
"LoadMcpServer",
"UnloadMcpServer",
"ListSkills",
"ReadSkill",
"CloseSkill",

// 委托加载范式所需工具（通常已在 AllowedToolNames 中）
"ListDelegations",
"GetDelegationSchema",
"SubmitDelegation",
```

### 推荐配置

| Role | MCP 直接加载 | Skill 直接加载 | AssistedDelivery 委托 |
|------|:---:|:---:|:---:|
| `AdapterRole` | ✅ | ✅ | ✅ |
| `GeneralBusinessRole` | ✅ | ✅ | ✅ |
| `LppExecutionRole`（LPP Phase 3） | ❌ | ❌ | ✅ |
| `CodeImplementationRole` | ❌ | ❌ | ❌ |
| `CodeAnalyzerRole` | ❌ | ❌ | ❌ |

> **原则**：高层 Agent（AdapterRole、GeneralBusinessRole、LPP）拥有加载和管理 MCP/Skill 的能力；执行层 Agent（CodeImplementationRole 等）不直接加载，由上层委托预装。

### 委托类型白名单

让 Agent 能用 `AssistedDelivery`：

```csharp
// RoleDefinition 中的 AllowedDelegationTypes
"AssistedDelivery"
```

---

## 常见问题

### Q: MCP Server 连接失败怎么办？

检查 Server 配置是否正确（stdio 的 Command + Arguments 或 HTTP 的 Url）。MCP Server 需要单独安装（如 `npm install @modelcontextprotocol/server-filesystem`）。

### Q: Skill 文件不生效？

- 确认文件放在正确的三层目录之一
- 确认文件扩展名为 `.md`
- 确认 YAML front matter 格式正确
- 等待 30 秒（SkillScanner 轮询间隔）后 `ListSkills` 查看
- 检查 SkillRegistry 日志

### Q: 如何调试 MCP 委托？

父 Agent 提交 `AssistedDelivery` 后阻塞等待。查看子 Agent 的对话历史或 DebugSystem 日志可追踪子 Agent 执行过程。

### Q: Skill 和 MCP Prompt 有什么区别？

- **Skill**：静态文件，从分层目录轮询扫描发现，内容固定
- **MCP Prompt**：动态内容，从 MCP Server 的 `GetPromptAsync` 获取，随 Skill 生命周期管理

两者在 `ReadSkill` 工具中对 Agent 透明——Agent 不区分 Skill 来源。

### Q: 可以同时加载多个 MCP Server 吗？

可以。每个 Server 的工具以 `{serverId}_` 为前缀，不会冲突。连接由 `McpConnectionModule` 统一管理。
