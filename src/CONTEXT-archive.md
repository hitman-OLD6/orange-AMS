# 存档/读档/归档/唤醒术语表

AMS 架构中 agent 持久化与生命周期管理的术语定义。涵盖序列化、存档、读档、归档、唤醒、Agent 三状态、归档原因、读档恢复编排、二进制附件等机制。

## 序列化/反序列化（Serialize/Deserialize）

**序列化/反序列化（Serialize/Deserialize）**：
模块/运行时对象级别的纯数据转换操作，是存档/读档的底层基础。序列化把对象的可持久化状态转换为中性数据载体（不碰外存 I/O），反序列化从中性数据载体填充对象状态。`ModuleBase` 统一实现 `IArchiveSerializable`（`Serialize()`/`Deserialize()`），采用 writer/reader 模式。无状态模块无需覆写（基类默认空操作，`Serialize` 返回空 `JsonObject`），但仍参与归档。agent 级的存档/读档协调所有模块的序列化。与存档/读档（agent 级技术操作）、归档/唤醒（业务状态转换）构成三层，不可混用。
_Avoid_: 存档（存档是 agent 级技术操作，序列化是模块级纯数据转换，二者不可混用）

**可持久化状态（Persistable State）**：
模块中可直接序列化的数据字段。如 ConversationModule 的对话历史条目列表。与运行时对象相对。模块的 Serialize/Deserialize 直接处理可持久化状态。
_Avoid_: 静态数据（static data，歧义）、模块数据（module data，泛指所有模块字段含运行时对象）

**运行时对象（Runtime Object）**：
模块中不可直接序列化的运行时基础设施，如 `Channel<FlowSignal>`、`BroadcastBlock<FlowEvent>`、`CancellationTokenSource`。运行时对象不实现 IArchiveSerializable，由持有它的模块代理处理--模块将运行时对象的逻辑状态提取为内部记录类型，嵌套入模块存档；Deserialize 时模块从存档重建运行时对象并回填状态。如 DelegationModule 持 FormattedDelegation 可持久化状态 + LinkedCts 运行时对象（存档记录取消状态），DelegationHandle 是运行时对象不存档（读档重建）。
_Avoid_: 临时对象（transient object，语义偏弱）

## 存档/读档/归档/唤醒

**存档（Save）**：
将 agent 运行时状态序列化到外存的技术操作。纯技术操作，不改变 agent 实例的活跃状态。存档协调所有模块和运行时对象的序列化，组装完整 agent 存档，处理外存 I/O 和存档 ID。
_Avoid_: 保存（save，作为泛义词）、持久化（persist，作为泛义词）、序列化（序列化是模块级操作，存档是 agent 级操作）

**读档（Load）**：
从外存反序列化并重建 agent 运行时状态的技术操作。纯技术操作，重建的 agent 实例是新对象（新内存地址），但保留存档时的 Agent.Id。运行时中断归档的子 agent 在父 agent 读档时自动递归读档恢复（经 agent-委托归档链，委托后端 `RestoreAsync` 启动子 RunAsync 继续未完成委托）；完成汇报归档的子 agent 不自动读档，存档数据保留等待手动唤醒。
_Avoid_: 恢复（restore，作为泛义词）、加载（load，作为泛义词）

**二进制附件（Binary Attachment）**：
存档目录中随 agent JSON 存档一起存储的二进制文件。与模块序列化正交--模块序列化写入 JSON，二进制附件通过 `ArchiveSystem.SaveBinaryAttachment(archiveBaseDir, archiveId, relativePath, sourcePath)` 直接拷贝到存档目录。读档时经 `LoadBinaryAttachment(archiveBaseDir, archiveId, relativePath, targetPath)` 恢复。路径净化：规范化 + 拒绝 `..` 穿越 + 锁定在存档根目录内。仅文件系统存档存储（`FileSystemArchiveStore`）支持，内存存储（`InMemoryArchiveStore`）不支持。（TKB SQLite `.db` 二进制附件已于 2026-07-27 重构中移除。）
_Avoid_: 附加入口（attachment entry，泛义）、额外文件（extra file，泛义）

**存档基础目录（BaseDirectory）**：
`IArchiveStore` 的默认接口属性 `string BaseDirectory => ""`，返回存储存档 JSON 的基础目录路径。`FileSystemArchiveStore` 实现为 `{workspaceRoot}/.ams/archives`；`InMemoryArchiveStore` 返回空字符串（内存存储无文件系统路径）。归档写入 `.ams` 受保护目录（通用工具不可访问），仅 ArchiveSystem 和 CONTEXT 工具可操作 `.ams` 内文件。
_Avoid_: 存储路径（storage path，泛义）

**归档（Archive）**：
agent 的业务状态转换 = 存档 + 标记归档原因。**归档不包含销毁**--销毁是框架独立操作，由委托后端或桥接层显式调用，内核其他模块不自动销毁。归档后 agent 可处于空闲态（在内存，未销毁）或归档态（不在内存，已销毁）。`GrillBackendModule` 的临时父引用和配对信号不归档。
_Avoid_: 存档（存档是技术操作，归档是业务状态，二者不可混用）

**归档调用链（Archive Call Chain）**：
归档触达 agent 的递归路径：AT/[归档管理器](../../src/Handles/CONTEXT.md)（唯一合法发起者，含未来定时归档）-> 句柄归档方法（递归载体，句柄负责调用 agent 的归档）-> agent 流程归档入口（`[CallerMemberName]` 白名单校验：AT/归档管理器/句柄归档方法名）-> 当前步骤的 archive 方法（承载归档逻辑）。句柄是链路的中介与递归表达，权限校验收口在流程归档入口一层，步骤实现不承担权限。
_Avoid_: 归档递归（不体现"链路各层职责"）、句柄归档链（只是链路的一段）

**自动激活列表（Auto-Activation List）**：
归档快照内"读档后需自动重跑的未完成句柄清单"（tool 句柄 + agent 句柄元数据）。读档恢复 = 恢复当前步骤位置 + 自动激活此列表内句柄（统一恢复模型，2026-08-18 裁定）。stop/prestop 产生的未完成项均入此列表，读档后恢复语义不再按中断方式分叉。
_Avoid_: 重试列表（仅表达重试，不含激活语义）、待恢复句柄（语义偏弱）

**AT 归档快照（AT Archive Snapshot）**：
主 agent 归档目录内的独立文件（`at-snapshot.json`），内容 = 句柄树元数据（每句柄 HandleId/父HandleId/TargetAgentId/[委托作用](../../Ams/src/CONTEXT-delegation.md)）+ 每个 agent 的当前步骤位置 + [自动激活列表](#自动激活列表auto-activation-list)。_[阶段 4 接线 2026-08-18]_ **覆盖式单文件 = 最新版快照**（裁定 3-a：每次主 agent 归档覆盖写入 at-snapshot.json，含空闲自动归档；`meta.json` 的 HandleTree 字段不再写入新数据，保留为可空字段做旧存档兼容）；读档主 agent 归档 -> 经 `LoadMainAgentHandleMetadata` 优先加载 at-snapshot.json（旧存档回退 modulesArray 的 HandleMetadata 条目）-> 按快照递归恢复整树。**已知限制（裁定 3-a）**：激活读档面向 `index.LatestArchiveId`（最新版）；历史版本激活读档用最新快照（StepId/激活列表为最新版值，快照不按版本存）。子 agent 存档仍嵌套 `children/` 目录，快照仅持 `ChildArchiveId` 引用；`meta.json` 保留路径索引职责。归档与工作区绑定。与运行时诊断用的 [句柄树快照](../../Ams/src/Handles/CONTEXT.md) 区分——本术语是归档持久化的快照。
_Avoid_: 句柄树快照（运行时诊断 DTO，勿混）

**归档管理器（Archive Manager）**：
内核层组件，由 [agent 任务](../../Ams/src/Handles/CONTEXT.md)（AT）持有/下辖，负责句柄元数据（[agent 归档元数据](../../Ams/src/Handles/CONTEXT.md)）的**引用 + 文件/数据持久化**（写静态归档文件 / 读静态归档文件）。AT 维护句柄实例 + 元数据的**完整视图**（内存态），归档管理器是该视图的持久化端。由原 UI/桥接层"归档管理器"（应用级归档浏览：`index.json`/`meta.json`/主 agent 归档列表/游离归档扫描/损坏检测）**移植到内核**并与 `ArchiveSystem` 的句柄相关职责**合并**而来。
分两层（Q8 裁定 a）：
- **持久化 I/O 核心**（app 级，跨 AT 复用）：读写静态归档文件、`index.json`/`meta.json`、游离归档扫描、损坏检测——**无 AT 也可用**（UI 初始界面直接走此层）；
- **句柄元数据视图**（AT 下辖）：AT 持有的内存句柄元数据视图 + 写入口，随 AT 生命周期。
_Avoid_: 应用级归档管理器（旧 UI 层组件，已并入内核）、（旧）`ArchiveSystem` 句柄职责

## Agent 三状态（Agent State）

agent 运行时的三种状态，由信号表达：
- **活跃态（Active）**：在内存 + 流程运行中（有 pending 工具/请求）。无 FlowIdleEvent。
- **空闲态（Idle）**：在内存 + 流程未运行（已归档但未销毁）。信号：FlowIdleEvent。agent 从活跃态进入空闲态时归档（存档+标记原因），但不销毁，保留在内存供查看/编辑。
- **归档态（Archived）**：不在内存 + 只在外存文件（已归档+已销毁）。信号：AgentUnregistered 事件。可被读档/唤醒恢复到活跃态。

状态转换：活跃->空闲（归档操作）/ 空闲->活跃（新请求/唤醒）/ 空闲->归档态（销毁操作）/ 归档态->活跃（激活读档/唤醒）。

## 读档模式（Load Mode）

读档有三种语义模式，区别在于是否激活生命周期：
- **激活读档（Activate Load）**：`ArchiveSystem.Load()`，完整读档含递归读档子 agent（恢复由根句柄 `AgentHandle.Restore()` 触发，Q6:b）。生成接入正式运行的 agent 树。**仅对主 agent 归档有效**--子 agent 归档禁止激活读档（无法恢复运行）。主 agent 归档的"激活"按钮走此路径。
- **查看读档（View Load）**：新概念。对任意归档（主/子）执行，读档生成[孤儿 agent](#孤儿-agent)，不激活生命周期，不递归读档子 agent。仅用于归档查看器展示对话记录 + 编辑消息。孤儿 agent 不接入正式运行，由归档查看器管理生命周期。
- **嵌入读档（Embed Load）**：对归档**子 agent** 的 UI 激活专用读档形态（需求 grill 裁定 Q1=a）。完整读档重建 agent 实例（保留 Agent.Id），注册进 AgentRegistry 并挂回原父节点（经父侧 `SubAgentBackendModule.ChildArchiveId` 定位），但**不激活生命周期**（不启动 RunAsync、不接恢复编排）。生成的子 agent 为空闲态，不接收用户输入（输入始终归主 agent），选中可查看对话/编辑。介于激活读档（接运行）与查看读档（孤儿 agent，不入注册表）之间。与"唤醒"（父 agent 工具触发、注入新内容重执行）语义不同。

## 展示模式（Display Mode）

模块的一种降级运行形态，用于不需要连接运行时服务的场景。展示模式下模块退化为纯文本容器 + 上下文贡献者：`IContextContributor.Build()` 正常工作（注入文本），但 `IToolVisibilityContributor.GetVisibleTools()` 返回空集，不创建/附着 System，不重建运行时引用。展示模式由模块的 `IsDisplayMode` 标志（init setter）控制，在 `Deserialize`/`ReadArchive` 时检查此标志跳过运行时重建逻辑。当前两个使用场景：(1) GrillBackendSystem 深拷贝父 agent 状态到临时父/验收者时，`DelegationBackendModule` 和 `DelegationModule` 以展示模式重建，使临时父/验收者能看到父的委托/汇报上下文而不连接后端运行时；(2) `ArchiveSystem.LoadForView` 查看看档生成孤儿 agent 时，后端模块同样以展示模式重建。深拷贝中仅拷贝 `HasReport=true` 且非提问者子 agent 的 `DelegationBackendModule` 实例。
_Avoid_: 只读模式（语义偏弱，不体现"退化为纯文本容器"的主动降级）；禁用模式（暗示模块完全不可用，但展示模式仍贡献上下文）

## 孤儿 agent（Orphan Agent）

查看读档生成的 agent 实例，由归档查看器管理（不接入正式运行）。从归档文件反序列化重建（保留存档时 Agent.Id），但不激活生命周期（不启动 RunAsync、不接恢复编排、不递归读档子 agent）。用户可在归档查看器中查看其对话记录并编辑消息，编辑结果写回存档文件。孤儿 agent 不在 AgentRegistry 中（或标记为查看态避免与正式 agent 混淆），关闭查看器时销毁。
_Avoid_: 查看副本（语义偏弱，不体现 agent 身份）

## 归档原因（Archive Reason）

归档时标记的业务原因，决定读档/唤醒的方式。四种归档原因（_[归档重构修订 2026-08-18]_ 容纳全部新触发，零扩充）：
- **运行时中断**：父 agent 归档时，活跃子 agent（委托未完成，`HasReport=false`）被迫归档。读档时自动恢复（继续未完成委托）。_[修订]_ [全局停止](../src/Systems/CONTEXT.md)（prestop/stop）递归归档的子 agent 归档归此类。
- **完成汇报**：子 agent 汇报后归档（委托已完成，`HasReport=true`）。读档时不自动恢复，仅可由父 agent 通过 `LoadAgentArchive` 工具手动唤醒（replace/inject）。_[修订]_ [中止](../src/Systems/CONTEXT.md)（abort）生成的中止汇报也是汇报（`HasReport=true` 天然区分），abort 归档归此类。
- **外部宿主请求（ExternalRequest）**：顶层 agent 由宿主程序请求归档，非子 agent 生命周期事件。不恢复不唤醒，仅作事后分析存档。_[修订]_ [单 agent 归档](../src/Systems/CONTEXT.md)的用户手动触发归此类。
- **主 agent 空闲自动存档（AutoSave）**：主 agent 进入[挂起步骤](../src/Systems/CONTEXT.md)空闲时自动归档整树（正常结束/用户中断/错误退出三种来源）。_[修订 2026-08-18]_ 触发者从 UI 桥接层（`FlowIdleEvent` 监听）改为**内核触发**（经[归档调用链](#归档调用链archive-call-chain)），桥接层仅保留 UI 消费；滚动清理（每 agent 最新 3 版）随存档写入归 [归档管理器](#归档管理器archive-manager)。

前两种归档原因通过 `DelegationBackendModule.HasReport` 自然区分，不需要显式字段；ExternalRequest 与 AutoSave 由宿主程序调用 `ArchiveSystem.Archive(agent, reason)` 显式传入（AutoSave 递归归档子 agent 时经 `DelegationBackendModule.ArchiveReasonOverride` 传递，子 agent 同样标记 AutoSave）。
_Avoid_: 归档类型（歧义）

## 唤醒（Reactivate）

读档 + 重新激活**完成汇报归档**的 agent。仅针对完成汇报归档的子 agent，由父 agent 通过 `LoadAgentArchive` 工具手动触发。可选 replace/inject 模式注入新委托内容。唤醒 = 从完成的委托（[句柄元数据](../../Ams/src/Handles/CONTEXT.md) + 其指向的归档）派生新句柄（复用旧 HandleId）+ 新后端服务 + 读档重建新 agent（复用旧 agent 模块归档的持久化状态，运行时对象一律新建），父 agent 注入新业务指示后重新执行一轮再汇报。_[读档重审 2026-08-22]_ 唤醒由阻塞 tool 改为异步返回（对齐 `SubmitDelegation`，主 agent 不等 + `OnChildReport` 推模式，子 agent 等待），不再复用内存实例。运行时中断归档的子 agent 不走唤醒路径--它在父读档时自动恢复。
_Avoid_: 激活（activate，作为泛义词）、重新激活（reactivate，作为泛义词--"唤醒"特指从完成汇报归档状态恢复）

## 读档恢复闭环（Restore Recovery Loop，替代旧"读档恢复编排" ADR 0027）

_[归档重构重命名 2026-08-18]_ `AgentHandle.Restore()`（去中心化递归读档入口）内实现的读档恢复，按 [AT 归档快照](#at-归档快照at-archive-snapshot)逐 agent 恢复：**快照步骤位置 -> 恢复入口映射**（WaitInput -> WaitInput；请求轮中断 BuildContext/Request/Parse -> BuildContext 重走；WaitHandles -> 激活列表重跑 + WaitHandles；PausedStep -> 保持暂停）+ [自动激活列表](#自动激活列表auto-activation-list)重跑。非委托 tool 调 `ToolFunction.RestorePendingAsync`（重建 Handle 走 `ToolExecutionSystem` 正常路径）；委托 agent 句柄经委托后端 `RestoreAsync`（读档子 Agent + 重建句柄 + 恢复执行）。`RunAsync` 不由恢复编排启动（归调用方：顶层宿主 / 后端 `RestoreAsync`）。旧"按四类（阻塞/异步 × 非委托/委托）分类"（ADR 0027）已由步骤位置映射取代。

## 阻塞执行表（Blocking Layer Table，ADR 0027，已删除）

_[归档重构修订 2026-08-18]_ 阻塞执行表归档分区（`blockingLayers`）已删除--被各步骤 archive 片段结构性取代（layer 信息已含于[自动激活列表](#自动激活列表auto-activation-list)的句柄元数据）。原 `AgentFlowModule.WriteBlockingLayers/ReadBlockingLayers`、`ArchivedBlockingLayers`、`BlockingLayerEntry` 移除。详见 `Tools/CONTEXT.md` 工具读档恢复章节的相应修订。

## TKB 数据库归档（已移除）

原 grill 模式下伴随主 agent JSON 存档的 SQLite 二进制附件归档，2026-07-27 重构中移除。需求/实现文档现由 DocManagerModule 通过文件系统管理（`.ams-docs/` 目录），与归档完全解耦（文档常驻磁盘，不随 agent 归档/读档）。ArchiveSystem 中的 TKB 备份/恢复逻辑已移除，TaskKBRefModule/TaskKBStore/KBConnectorModule 已删除。

## 游离归档（Orphaned Archive）

存档目录（`.ams/archives/`）中存在但框架级 `index.json` 未索引的主 agent 归档。可能因 index 损坏丢失、手动拷贝存档目录进入等产生。框架启动时通过目录扫描兜底纳入 index。与[孤儿 agent](#孤儿-agent-orphan-agent)（查看读档生成的 agent 实例）是不同概念。
_Avoid_: 孤儿归档（与"孤儿 agent"混淆）

## 归档目录结构（Archive Directory Structure）

`.ams/archives/` 内部的嵌套目录结构，按主 agent 为根目录组织。主 agent 存档直接放在 `{mainAgentId}/` 下，子 agent 递归嵌套在 `children/{subAgentId}/` 下。框架级 `index.json` 索引所有主 agent；主 agent 级 `meta.json` 记录子 agent 树结构 + 路径映射，供 `Load(archiveId)` 定位存档文件。损坏检测：主 agent 归档目录中无 `.json` 文件 = 损坏，框架不加载。

## 存档 ID（Archive Id）

agent 存档的唯一标识，格式为 `{AgentId}#{版本号}`。由 AgentID + 单调递增版本号组成。同一 agent 可有多个存档版本（多存档）。agent 间引用（如 `DelegationBackendModule` 引用子存档）记录**完整存档 ID**（含版本号），读档时精确读那个版本；AgentRegistry 活跃 agent 查找用 AgentID（从存档 ID 提取）。
_Avoid_: Agent ID（Agent ID 是 agent 实例标识，存档 ID 含版本号，二者不同）

## 存档方向与存档顺序

存档 ID 引用方向为根->叶子（父存档引用子存档 ID，对应"自顶向下存档链"）；存档执行顺序为叶子->根（叶子 agent 先存档获得存档 ID，父 agent 存档时引用子的完整存档 ID）。读档执行顺序同为叶子->根（子先读档重建，父再读档重建，父读档时引用的子存档 ID 已就绪）。
