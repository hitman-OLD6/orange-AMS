# ADR 0037: grill 机制最终实现设计

**日期**: 2026-07-20

**状态**: 已接受

**影响范围**: 架构级（grill 完整实现：委托后端、双阶段 Role、CONTEXT 继承、文档编辑工具链、上下文注入策略、流程保护机制）

**相关 ADR**:
- ADR 0028（grill 概念设计，已过期）→ 大部份被本 ADR 取代
- ADR 0035（迁移到新委托后端）→ 核心架构决策
- ADR 0036（提示词重设计）→ 提示词策略

## 背景

grill 模式经两轮实现 grill（S1-S8 + V1-V5）和三轮实测修复后定稿。本文档综合记录最终架构和全部关键决策，取代 ADR 0028 中已过期的部分。

## 架构总览

```
┌─────────────────────────────────────────────────────┐
│  SubAgentBackendSystem.ExecuteAsync                 │
│  ├─ IsGrillModeEnabled() → 判断 grill 启用          │
│  ├─ AssembleChildOptionsWithGrill()                 │
│  │   ├─ 初始 Role = GrillAlignerRole                │
│  │   └─ 预注册两套工具并集（GrillAlignerRole + BoundRole）│
│  ├─ 注册 GrillDelegationModule + KBConnectorModule   │
│  └─ 启动子 agent RunAsync                           │
│                                                      │
│  子 agent（GrillAlignerRole）→ AskQuestion            │
│  └─ → GrillBackendSystem.EnsureTempParent()         │
│      ├─ 克隆父 agent → 临时父（GrillAnswererRole）    │
│      │   ├─ KBConnectorModule {OverrideFileId=父id}  │
│      │   └─ GrillAnswererModule {AnswerSignal}      │
│      ├─ SubmitUserInput(question) → 临时父处理       │
│      └─ await signal.Task ← AnswerComplete 解除      │
│                                                      │
│  子 agent → SwitchToImplementation                  │
│  ├─ 切 Role → BoundRoleId（工具集自动切换）           │
│  ├─ Phase = Implementation                          │
│  └─ 销毁临时父                                       │
└─────────────────────────────────────────────────────┘
```

## 决策

### D1: CONTEXT 继承——统一只读 + 默认注入父一级回归（S1 裁定）

推翻 Q5/Q8/Q16 部分裁定：

| 旧（ADR 0028） | 新 |
|---------------|-----|
| 默认继承已废弃 | **默认注入父一级回归**：子 agent 自动只读直系父的 CONTEXT（无需 tool） |
| 额外继承子可写 | **所有继承统一只读**：所有 agent 只能写自己的 CONTEXT（file_id=agent_id） |
| author 归属 | **file_id 归属**：file_id = agent_id，隐式文件，不新增 files 表 |

**四来源 CONTEXT 可见性模型**：
1. 自己拥有（file_id=agent_id，默认注入，可写）
2. 默认注入父一级（直系父，只读，自动）
3. 额外继承（父用 InheritContext tool 显式指定，只读，多级可传递）
4. 全局搜索（SearchContext tool，FTS 全树搜索，限流 20 条）

**数据层**（`TaskKBStore`）：
- `entries` 表：`file_id` 列 + `UNIQUE(file_id, name)` 约束（L2 先到先得锁）
- `context_extra_inheritance` 表：`(child_file_id, source_file_id, inherited_by_agent_id)`，存原始来源（非中间传递者）
- `documents` 表：`doc_id`（= DelegationBindingId），upsert 模式
- 实现文件：`TaskKBStore.cs`、`KBConnectorModule.cs`

### D2: GrillBackend 委托后端类型

与 `SubAgentBackend`、`InternalDelegationBackend` 并列的独立委托后端：

| 组件 | 文件 | 职责 |
|------|------|------|
| `GrillBackendDefinition` | `Definitions/GrillBackendDefinition.cs` | TypeId="GrillBackend"，注册到 `BackendDefinitionRegistry` |
| `GrillBackendModule` | `Modules/GrillBackendModule.cs` | 持 `TempParentAgent`（不归档）+ `CurrentAnswerSignal`（不归档） |
| `GrillBackendSystem` | `Systems/GrillBackendSystem.cs` | `EnsureTempParent()` 创建临时父，`DestroyTempParent()` 销毁 |

GrillBackend 不走传统 `ExecuteAsync` fire-and-forget 流程。`AskQuestion` 工具直接编排：创建/复用 GrillBackend → `EnsureTempParent` → 信号管理。

**临时父创建**：
- Role = `GrillAnswererRole`，注入 `GrillAnswererModule` + `KBConnectorModule`
- `KBConnectorModule.OverrideFileId = 父 agent_id`（共享父的 CONTEXT）
- `KBConnectorModule.SetStore(store)`（临时父无 DelegationModule，FindRootAgent 会失败）
- 临时父引用存 `GrillBackendModule.TempParentAgent`（不归档）

**V2 裁定**：单临时父跨多轮。首个 AskQuestion 创建，后续复用。SwitchToImplementation 或子退出后销毁。

### D3: AskQuestion/AnswerComplete 信号模式

替换旧的询问-解答协议（`SubmitInquiry`/`ReplyInquiry`/`CloseInquiry`）：

```
子 agent AskQuestion
  → 创建 TaskCompletionSource<bool>
  → 注入到临时父 GrillAnswererModule.AnswerSignal
  → tempParent.SubmitUserInput(question)
  → await signal.Task（阻塞工具执行，超时 8 分钟）

临时父 AnswerComplete
  → answerer.AnswerSignal.TrySetResult(true)
  → SetLayerAsync(context.LayerId, true)（标记异步层，防止额外轮）
```

**超时善后**（8 分钟）：
```
catch (OperationCanceledException)
  → 清理信号引用
  → backendSystem.DestroyTempParent()（销毁临时父，释放 AI 连接）
  → 返回友好错误"临时父已销毁，请重新提问"
```

**AnswerComplete 异步层标记**：临时父在同一轮调用写入工具 + AnswerComplete 后，`SetLayerAsync` 标记当前层为异步，防止投递 `LayerCompleteSignal` 触发临时父额外空跑一轮。下次 `AskQuestion` 的 `UserInputSignal` 自然唤醒临时父。

### D4: 委托子 agent 空回复保护

`RunFlowSystem` 在"无工具调用 + 无未完成阻塞层"分支增加空回复保护：

```
if (Owner.GetModule<DelegationModule>() is not null && _idleRetryCount < 3)
{
    _idleRetryCount++;
    Owner.Conversation.AddUserInput("请继续执行任务，或使用 SubmitReport 提交汇报。");
    continue; // 重建上下文，重新请求 LLM
}
```

- 委托子 agent 空闲时注入提醒，最多重试 3 次
- 有工具调用时重置计数器（agent 在正常工作）
- 重试耗尽后正常进入 FlowIdle

### D5: 文档编辑工具三件套

| 工具 | 场景 | token 开销 |
|------|------|-----------|
| `WriteImplementationDoc` | 首次创建或全量重写 | 高（全量） |
| `AppendToImplementationDoc` | **追加续写**（最常见，每轮 Q&A） | 低（仅新内容） |
| `ReplaceInImplementationDoc` | 编辑已有文本 | 低（oldText 尽量短，仅匹配要改的句子） |

**工具选择铁律**（提示词层 + Schema 层双重强化）：
- 追加 → `AppendToImplementationDoc`（只传新内容）
- 修改已有 → `ReplaceInImplementationDoc`（oldText 尽量短）
- 首次/全量 → `WriteImplementationDoc`（仅这两种情况）
- **禁止用 Replace 追加，禁止用 Write 更新已有文档**

**Store 层**：`TaskKBStore.AppendToDocument` —— 读取当前内容 → 拼接 `\n` + 新内容 → 写回。

**子 agent 侧**：`ReplaceInRequirementDoc`、`AppendToRequirementDoc`（操作同一物理文档，子视角）。

### D6: "计划文档" section — 上下文末尾注入

将 `kb-requirement` 重命名为 `计划文档`，移到 `SectionOrder` 末尾：

```
DefaultSectionOrder:
  system, instruction, goal,
  kb-context,
  tool, document,
  operation-log, hard-info-table, conversation, inquiry, delegation,
  plan,
  计划文档   ← 末尾，每轮变化仅影响尾部缓存
```

**Build 注入顺序**：
1. 分隔提示：`"--- 以上为对话历史，以下为任务计划文档（每轮可能更新） ---"`
2. 需求文档（全文，`[doc_id: xxx]`）
3. 实现文档（窗口化，`[doc_id: xxx]`）

自身需求文档始终全文不窗口化（agent 无需 ReadKbDocument 即可阅读）。

### D7: Role 切换后工具自动可见

子 agent 创建时预注册 **GrillAlignerRole + BoundRole** 的 AllowedToolNames 并集：

```csharp
var toolRegistry = BuildChildToolRegistry(grillAlignerRole);
var boundRoleDef = RoleDefinitionRegistry.Get(Module.BoundRoleId);
if (boundRoleDef is not null) {
    foreach (var tool in Owner.ToolRegistry.GetAll()) {
        if (!grillAlignerRole.AllowedToolNames.Contains(tool.Name)
            && boundRoleDef.AllowedToolNames.Contains(tool.Name))
            toolRegistry.Register(tool);
    }
}
```

`SwitchToImplementation` 调用 `SwitchRole` → `ApplyRole` 更新 AllowedToolNames → 已注册的工具自动可见。`GrillDelegationModule.GetVisibleTools` 在 Phase ≠ Alignment 时返回空集（避免 LLM 错误调用对齐工具）。

### D8: 模块工具可见性分工

| 模块 | 贡献的工具 |
|------|-----------|
| `RoleModule`（基线白名单） | Role 的 `AllowedToolNames` |
| `KBConnectorModule` | `SearchContext`, `ReadKbDocument`, `AdjustKbWindow`, `CloseKbWindow`, `WriteContextEntry`, `WriteImplementationDoc`, `InheritContext`, `ReplaceInImplementationDoc`, `ReplaceInRequirementDoc`, `AppendToImplementationDoc`, `AppendToRequirementDoc` |
| `GrillDelegationModule`（仅 Alignment） | `AskQuestion`, `SwitchToImplementation` |
| `GrillAnswererModule` | `AnswerComplete` |

### D9: grill 模式启用判定

`SubAgentBackendSystem.IsGrillModeEnabled()` 沿 `DelegationModule.ParentAgentId` 链搜索 `TaskConfigModule.EnableGrillMode`。同时要求 `GrillAlignerRole` 已注册到 `RoleDefinitionRegistry`。任一不满足 → 退化为非 grill。

`TaskKBRefModule` 由 app 层 `OrangeApp.CreateMainAgent(enableGrillMode=true)` 负责注入和初始化，`SubAgentBackendSystem` 不注入（V4 自裁定）。

### D10: 归档适配

主 agent 归档时：
1. `TaskKBRefModule.GetStore().BackupTo(临时路径)`
2. `ArchiveSystem.SaveBinaryAttachment(存档目录, archiveId, "tkb/{agentId}.db", 临时路径)`

读档恢复时：
1. `ArchiveSystem.LoadBinaryAttachment(...)`
2. `TaskKBRefModule.RestoreFromArchive(恢复路径)`

`GrillDelegationModule` 的 `Phase/DelegationBindingId/BoundRoleId` 已持久化（`WriteArchive`/`ReadArchive`）。临时父不归档，读档后 Phase=Alignment 时下次 AskQuestion 重建。

## 讨论中使用的相关文档

| 文档 | 路径 | 用途 |
|------|------|------|
| CONTEXT-grill.md | `Ams/src/CONTEXT-grill.md` | Grill 术语表（file_id 归属、四来源可见性、双轨写入制、文档同一性） |
| ADR 0028 | `docs/adr/0028-grill模式任务知识库与访问矩阵.md` | 原始概念设计（部分已过期） |
| ADR 0035 | `docs/adr/0035-grill-mechanism-to-new-delegation.md` | 迁移到新委托后端的核心架构决策 |
| ADR 0036 | `docs/adr/0036-grill-prompt-redesign.md` | 提示词重设计决策 |
| 实现.md | `grill/grill-mechanism-to-new-delegation/实现.md` | 6 阶段可执行实现计划 |
| 实现-grill计划.md | `grill/grill-mechanism-to-new-delegation/实现-grill计划.md` | S1-S8 + V1-V5 grill 决策记录 |

## 关键代码文件

| 文件 | 角色 |
|------|------|
| `src/TaskKBStore.cs` | 统一存储：entries + documents + extra_inheritance 表 |
| `src/Modules/KBConnectorModule.cs` | KB 连接器：Build 注入 + 工具可见性贡献 |
| `src/Modules/GrillDelegationModule.cs` | Grill 委托状态：Phase + BindingId + IToolVisibilityContributor |
| `src/Modules/GrillAnswererModule.cs` | 临时父回答模块：AnswerSignal + AnswerComplete 可见性 |
| `src/Modules/GrillBackendModule.cs` | Grill 后端模块：TempParentAgent + CurrentAnswerSignal |
| `src/Modules/TaskKBRefModule.cs` | TKB 引用模块：store 持有 + dbPath 暴露 |
| `src/Definitions/GrillAlignerRole.cs` | Grill 对齐 Role：提问 + CONTEXT 编辑 + 客观守门 |
| `src/Definitions/GrillAnswererRole.cs` | Grill 解答 Role：文档编辑 + AnswerComplete |
| `src/Definitions/GrillBackendDefinition.cs` | Grill 后端定义：TypeId="GrillBackend" |
| `src/Systems/GrillBackendSystem.cs` | Grill 后端编排：EnsureTempParent + DestroyTempParent |
| `src/Systems/SubAgentBackendSystem.cs` | 子 agent 后端：grill 模式检测 + 双套工具注册 |
| `src/Systems/RunFlowSystem.cs` | 流程编排：空回复保护（委托子 agent 重试） |
| `src/Tools/BuiltIn/GrillFlowTools.cs` | Grill 工具集（8 工具） |
| `src/Context/BuildContext.cs` | Section 顺序："计划文档"末尾 |
| `src/Serialization/IArchiveStore.cs` | 存档接口：BaseDirectory 属性 |
| `src/Systems/ArchiveSystem.cs` | 归档系统：TKB 二进制备份/恢复 |

## 后果

- grill 模式从搁置状态（ADR 0032 "grill 模式：搁置，仅框架接口预留"）变为完整实现
- CONTEXT 继承从"默认继承废弃 + 额外继承可写"改为"默认注入父一级 + 统一只读"
- 文档编辑从"WriteImplementationDoc 全量写入"改为三工具链（Write/Append/Replace）
- "计划文档"移至上下文末尾，减少 LLM 缓存失效
- AnswerComplete 异步层标记防止临时父空跑，空回复保护防止子 agent 死锁
- 8 分钟超时 + 临时父销毁善后，防止资源泄漏
