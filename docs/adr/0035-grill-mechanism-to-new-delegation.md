# ADR 0035: grill-mechanism-to-new-delegation 实现

**日期**: 2026-07-19

**状态**: 已接受

**影响范围**: 架构级（grill 模式委托后端、CONTEXT 继承语义、TKB 数据层、归档二进制附件）

## 背景

ADR 0032（委托后端架构重构）将委托抽象为可插拔的"委托后端"，`GrillBackendModule` 以骨架类预留（"grill 模式：搁置，仅框架接口预留"）。ADR 0028（grill 模式任务知识库）完成了 grill 模式的概念设计，但未与委托后端体系集成。

需求/实现 grill 计划 `grill\grill-mechanism-to-new-delegation\实现.md` 经过两轮 grill（S1-S8 + V1-V5）完成定稿，将 grill 模式完整迁移到委托后端体系。本文档记录实现过程中的关键架构决策。

## 决策

### 1. CONTEXT 继承语义重大修订

推翻 Q5/Q8/Q16 部分裁定，建立统一只读继承模型：

| 旧模型 | 新模型 | 依据 |
|--------|--------|------|
| 默认继承已废弃（Q16） | 默认注入父一级回归（S1） | 子 agent 自动只读父的 CONTEXT |
| 额外继承子可写（Q5/Q8） | 所有继承统一只读（S1） | 所有 agent 只能写自己的 CONTEXT |
| author 归属（Q16） | file_id 归属 = agent_id（S1） | 隐式文件，不新增 files 表 |

**四来源 CONTEXT 可见性模型**（S1 裁定）：
① 自己拥有（file_id=agent_id，天然可见）
② 默认注入父一级（直系父的 CONTEXT，只读，无需 tool）
③ 额外继承（父用 InheritContext tool 显式指定，只读，多级可传递）
④ 全局搜索（SearchContext tool，全树搜索，限流）

实现位置：`CONTEXT-grill.md` 术语更新 + `TaskKBStore.QueryInheritedEntries` + `KBConnectorModule.Build()`。

### 2. GrillBackend — 新委托后端类型（并行于 SubAgentBackend）

ADR 0032 第 104 行标注"grill 模式：搁置，仅框架接口预留"。本次实现将 `GrillBackend` 从骨架类填充为完整的委托后端类型，与 `SubAgentBackend` 并行：

- **GrillBackendDefinition**（`Definitions/GrillBackendDefinition.cs`）：TypeId="GrillBackend"，注册到 `BackendDefinitionRegistry` 静态构造函数
- **GrillBackendModule**（`Modules/GrillBackendModule.cs`）：`DelegationBackendModule` 子类，持 `TempParentAgent`（临时父引用，不归档）+ `CurrentAnswerSignal`（配对信号，不归档）
- **GrillBackendSystem**（`Systems/GrillBackendSystem.cs`）：`IDelegationBackendSystem` 实现，`EnsureTempParent()` 创建临时父

GrillBackend 不走传统 `ExecuteAsync` 流程。AskQuestion 工具直接编排：创建/复用 GrillBackend → EnsureTempParent → 创建信号 → 投递提问 → await 信号。

### 3. AskQuestion/AnswerComplete 阻塞信号模式

替换旧的询问-解答协议（SubmitInquiry/ReplyInquiry/CloseInquiry，旧 `InquiryModule`），采用工具间配对信号模式：

```
子 agent（GrillAlignerRole）
  └─ AskQuestion(question)
       ├─ 创建/获取 GrillBackendModule
       ├─ EnsureTempParent（V2：单临时父跨多轮）
       ├─ 创建 TCS<bool> 信号
       ├─ 注入临时父 GrillAnswererModule.AnswerSignal
       ├─ 投递提问到临时父（SubmitUserInput）
       └─ await 信号.Task  ←─┐ 阻塞            │
                               │                  │
临时父（GrillAnswererRole）    │                  │
  └─ 阅读提问                 │                  │
  └─ 使用只读工具调查         │                  │
  └─ WriteContextEntry（写父 CONTEXT）           │
  └─ WriteImplementationDoc（= 子需求文档）      │
  └─ InheritContext（可选）                      │
  └─ AnswerComplete ──────────┘ signal.SetResult(true)
```

实现位置：`GrillFlowTools.AskQuestion`（async Task<ToolResult>）+ `GrillFlowTools.AnswerComplete`。

### 4. 临时父 Agent — OverrideFileId 机制

临时父（V2 裁定 a：单临时父跨多轮）是父 Agent 的克隆，持 `GrillAnswererRole` + `GrillAnswererModule` + `KBConnectorModule`。关键设计：

- **KBConnectorModule.OverrideFileId** = 父 agent_id，使临时父的 `Build()` 和 `WriteContextEntry` 操作父的 CONTEXT（非自己的 ID）
- **KBConnectorModule.SetStore()**：直接注入 TaskKBStore 引用（临时父无 DelegationModule，`FindRootAgent()` 会失败）
- **临时父不归档**（Q7 裁定，`GrillBackendModule.WriteArchive` 为空）
- **临时父读档重建**：下次 AskQuestion 时 `EnsureTempParent` 检测 `TempParentAgent==null` → 重新创建

### 5. KBConnectorModule — IToolVisibilityContributor（7 工具）

`KBConnectorModule` 新增 `IToolVisibilityContributor` 接口，贡献 KB 基础工具可见性（替代旧的手工排他注入）：

```csharp
GetVisibleTools() → [
    "SearchContext", "ReadKbDocument", "AdjustKbWindow", "CloseKbWindow",
    "WriteContextEntry", "WriteImplementationDoc", "InheritContext"
]
```

- 子 agent（GrillAlignerRole）持有 KBConnectorModule → Build() 注入自有+继承 CONTEXT + 文档
- 临时父持有 KBConnectorModule（OverrideFileId=父 agent_id）→ Build() 注入父的 CONTEXT + 实现文档
- 父本体也持有 KBConnectorModule → 可写自己的 CONTEXT（WriteContextEntry）+ 实现文档（WriteImplementationDoc）

### 6. Tool 可见性分离 — 按职责分配

工具可见性按模块职责分离，不再靠 `GrillAlignerRole.AllowedToolNames` 单一白名单：

| 工具 | 贡献模块 | 可见于 |
|------|----------|--------|
| AskQuestion / SwitchToImplementation | GrillDelegationModule | 子 agent |
| AnswerComplete | GrillAnswererModule | 临时父 |
| WriteContextEntry / WriteImplementationDoc / InheritContext | KBConnectorModule | 子 agent / 临时父 / 父本体 |
| SearchContext / ReadKbDocument / AdjustKbWindow / CloseKbWindow | KBConnectorModule | 子 agent / 临时父 / 父本体 |

### 7. SubAgentBackendSystem — 自检测 grill 模式

`SubAgentBackendSystem.ExecuteAsync` 不注入 `TaskKBRefModule`（V4 自裁定），由 app 层 `OrangeApp.CreateMainAgent` 负责注入+初始化。子系统通过 `IsGrillModeEnabled()` 沿 agent 树向上搜索 `TaskConfigModule.EnableGrillMode` 判断是否启用 grill 模式。

启用时：`AssembleChildOptionsWithGrill`（初始 Role=GrillAlignerRole）→ 注册 `GrillDelegationModule` + `KBConnectorModule`。

### 8. TKB 数据库二进制附件归档

TKB SQLite 数据库（`.db` 文件）不通过模块序列化，而作为二进制附件随主 agent 归档：

- **归档**：`ArchiveSystem.Archive()` → 检测 `TaskKBRefModule` → `store.BackupTo(tempPath)` → `SaveBinaryAttachment(archiveBaseDir, archiveId, "tkb/{agentId}.db", tempPath)`
- **读档**：`ArchiveSystem.BuildAgentFromArchive()` → 检测 `TaskKBRefModule` → `LoadBinaryAttachment(archiveBaseDir, archiveId, "tkb/{agentId}.db", tempPath)` → `RestoreFromArchive(tempPath)`
- **BaseDirectory**：`IArchiveStore` 新增默认接口属性 `BaseDirectory => ""`，`FileSystemArchiveStore` 实现为 `{workspaceRoot}/archives`

### 9. GrillAlignerRole / GrillAnswererRole — 独立 Role 定义

两 Role 作为 `RoleDefinition` 的子类（单例模式）注册到 `RoleDefinitionRegistry`（`OrangeApp.RegisterBuiltInDefinitions`）：

| Role | 用途 | 持有者 | 关键工具 | AllowContextWrite |
|------|------|--------|----------|-------------------|
| GrillAlignerRole | grill 对齐阶段子 agent | 子 agent（初始） | AskQuestion / SwitchToImplementation / WriteContextEntry / SearchContext / 只读 Basic | true（Q5 例外） |
| GrillAnswererRole | 临时父（代父回答） | 临时父 Agent | AnswerComplete / WriteContextEntry / WriteImplementationDoc / InheritContext / SearchContext / 只读 Basic | true |

### 10. GrillDelegationModule — 委托两阶段状态

`GrillDelegationModule` 持对齐/实现两阶段状态（`GrillPhase.Alignment` / `GrillPhase.Implementation`），并实现 `IToolVisibilityContributor` 贡献 `AskQuestion` / `SwitchToImplementation`。

`SwitchToImplementation` 调用时检查客观守门条件（需求文档非空）→ `agent.Role.SwitchRole(BoundRoleId)` → `GrillPhase = Implementation` → 销毁临时父。

## 接口摘要

### 数据层

```csharp
// TaskKBStore（file_id 归属模型）
IReadOnlyList<ContextEntry> QueryContextEntriesByFileId(string fileId);
IReadOnlyList<ContextEntry> QueryInheritedEntries(string agentId, IReadOnlySet<string> parentFileIds, IReadOnlySet<string> extraSourceFileIds);
IReadOnlyList<string> QueryExtraInheritances(string childFileId);
void AddExtraInheritance(string childFileId, string sourceFileId, string inheritedByAgentId);
IReadOnlyList<ContextEntry> SearchContext(string query, int limit = 20);
bool WriteContextEntry(string fileId, string type, string name, string definition);
void WriteRequirementDoc(string docId, string content, string implementer, string requester);
DocumentRecord? QueryRequirementDoc(string agentId);
IReadOnlyList<DocumentRecord> QueryImplementationDocs(string agentId);
void BackupTo(string path);
void RestoreFrom(string path);
```

### 模块层

```csharp
// KBConnectorModule : ModuleBase, IContextContributor, IToolVisibilityContributor
string? OverrideFileId;        // 临时父覆写为父 agent_id
bool GrillEnabled;             // 是否启用 grill
string EffectiveFileId         // OverrideFileId ?? Owner.Id
IReadOnlyCollection<string> GetVisibleTools()  // 7 工具
void SetStore(TaskKBStore)     // 直接注入 store（临时父路径）

// GrillBackendModule : DelegationBackendModule
Agent? TempParentAgent;        // 临时父引用（不归档）
TaskCompletionSource<bool>? CurrentAnswerSignal;  // 配对信号（不归档）

// GrillDelegationModule : ModuleBase, IToolVisibilityContributor
string BoundRoleId;            // 实现阶段 RoleId
GrillPhase Phase;              // Alignment / Implementation
string DelegationBindingId;    // 文档关联 ID（doc_id）
IReadOnlyCollection<string> GetVisibleTools()  // AskQuestion, SwitchToImplementation

// GrillAnswererModule : ModuleBase, IToolVisibilityContributor
TaskCompletionSource<bool>? AnswerSignal;  // 配对信号（不归档）
string? ChildAgentId;          // 关联子 agent ID
IReadOnlyCollection<string> GetVisibleTools()  // AnswerComplete

// TaskKBRefModule : ModuleBase
string DbPath;                 // 数据库文件路径（供 ArchiveSystem）
TaskKBStore GetStore();        // 获取/初始化 store
void RestoreFromArchive(string path);  // 从归档恢复
```

### 系统层

```csharp
// GrillBackendSystem : SystemBase, IDelegationBackendSystem
void EnsureTempParent(Agent childAgent, GrillDelegationModule grillDelegation);
void DestroyTempParent();

// SubAgentBackendSystem（新增方法）
AgentOptions AssembleChildOptionsWithGrill(RoleDefinition, DelegationDefinition);
bool IsGrillModeEnabled();     // 向上搜索 TaskConfigModule.EnableGrillMode
```

### 定义层

```csharp
// GrillBackendDefinition : BackendDefinition
// TypeId = "GrillBackend"，注册到 BackendDefinitionRegistry

// GrillAlignerRole : RoleDefinition
// RoleId = "GrillAlignerRole"

// GrillAnswererRole : RoleDefinition
// RoleId = "GrillAnswererRole"
```

### 工具层

```csharp
// GrillFlowTools
Task<ToolResult> AskQuestion(string question, ToolCallContext, CancellationToken);   // 子→临时父，阻塞
ToolResult SwitchToImplementation(ToolCallContext);   // 客观守门 + 切 Role
ToolResult AnswerComplete(ToolCallContext);            // 临时父→子，解除阻塞
ToolResult WriteContextEntry(string type, string name, string definition, ToolCallContext);
ToolResult WriteImplementationDoc(string content, ToolCallContext);
ToolResult InheritContext(string sourceFileId, string childAgentId, ToolCallContext);
```

### 归档层

```csharp
// IArchiveStore（新增）
string BaseDirectory => "";  // 默认接口实现

// FileSystemArchiveStore（新增）
string BaseDirectory => Path.Combine(_workspaceRoot, "archives");

// ArchiveSystem（新增步骤）
// Archive(): TaskKBRefModule → BackupTo → SaveBinaryAttachment("tkb/{agentId}.db")
// BuildAgentFromArchive(): LoadBinaryAttachment("tkb/{agentId}.db") → RestoreFromArchive
```

## 影响

- CONTEXT 继承语义从"双轨（默认废弃+额外可写）"改为"统一只读+默认注入父一级回归"
- `GrillBackend` 从骨架类填充为完整的委托后端类型，与 `SubAgentBackend` 并列
- 旧的询问-解答协议（SubmitInquiry/ReplyInquiry/CloseInquiry/InquiryModule）被 AskQuestion/AnswerComplete 阻塞信号模式取代（`#if false` 中的代码仍保留作参考）
- `KBConnectorModule` 新增 `IToolVisibilityContributor`（7 工具），`OverrideFileId` 机制，`SetStore` 注入路径
- TKB SQLite 数据库作为二进制附件随主 agent 归档/读档（`SaveBinaryAttachment`/`LoadBinaryAttachment` 首次用于生产路径）
- `SubAgentBackendSystem.ExecuteAsync` 新增 grill 模式自检测（`IsGrillModeEnabled`）和 `AssembleChildOptionsWithGrill`
- 工具可见性从单一 Role 白名单变为模块级分离（GrillDelegationModule / GrillAnswererModule / KBConnectorModule 分头贡献）

## 术语

参见 `src/CONTEXT-grill.md`（S1/V3 裁定已全面更新）。关键术语变化：

| 旧术语 | 新术语 | 说明 |
|--------|--------|------|
| 默认继承废弃 | 默认注入父一级回归 | S1 裁定，直系父 CONTEXT 自动只读注入 |
| 继承可写（子写父） | 继承统一只读 | S1 裁定，推翻 Q5/Q8 |
| author 归属 | file_id 归属 | file_id = agent_id |
| 三来源可见性 | 四来源可见性 | 新增"默认注入父一级" |
| 询问-解答协议 | AskQuestion/AnswerComplete 信号 | 旧协议 #if false，新协议阻塞信号模式 |
| SubAgentBackend 控制临时父 | GrillBackend 独立控制 | 不把临时父当子 Agent 的 SubAgent |
| KBConnectorModule 4 工具 | KBConnectorModule 7 工具 | 新增 WriteContextEntry/WriteImplementationDoc/InheritContext |

## 相关 ADR

- ADR 0023：委托机制阶段 3-6 实现 grill 修订
- ADR 0028：grill 模式任务知识库与访问矩阵（概念设计，本文档为实现落地）
- ADR 0032：委托后端架构重构（GrillBackend 从骨架类填充）
- ADR 0031：询问-解答机制（被本文档的 AskQuestion/AnswerComplete 信号模式取代）
