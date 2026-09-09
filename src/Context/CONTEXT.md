# 上下文构建管线术语表

AMS 架构中上下文构建管线的术语定义。涵盖操作容器/上下文容器/容器条目、贡献者机制、构建优先度、片段消息密封、对话历史数据模型等。

## 上下文构建管线

**上下文操作容器（Context Operation Container）**：
构建 LLM 请求时，上下文构建机制创建的空操作类容器，在上下文贡献者之间链式传递。贡献者的构建方法往操作容器里注入操作类（容器条目注入、替换、删除、插入等），不直接修改消息或容器条目。是构建过程的中间产物。
_Avoid_: 上下文容器（context container，此名专指应用操作后的纯数据容器）

**上下文容器（Context Container）**：
应用全部操作类后产出的纯数据容器，单纯由容器条目（ContainerEntry）组成。是操作容器的应用结果，不含操作类。可分段。是最终 LLM API 请求格式数据的前身。
_Avoid_: 上下文快照（context snapshot）、消息列表（message list）、操作类容器（operation container，此名专指上下文操作容器）

**容器条目（Container Entry）**：
上下文容器的基本组成单元，是**消息容器**（包裹 1 条或多条消息 + 构建元数据）。操作类注入的是容器条目，不是裸消息——即使是单条消息也必须先包裹成容器条目再注入。容器条目是上下文容器内定位和编辑的最小单元。
**关键约束**：条目是消息容器，消息和条目不能混用。一个条目可包裹多条消息（如解析结果类条目包裹 1 条助手消息 + 2N 条 tool 消息），也可包裹单条消息（如用户输入条目）。条目内的消息集合在创建时确定协议合规顺序（如 OpenAI 1+2N 配对），容器保持通用不折叠。条目本身不持有 section 属性——section 是操作类（如 `InjectOperation`）的属性，注入时指定目标 section，条目只是被注入的数据载体。

**统一消息提取**：所有容器条目（无论子类）都提供统一的消息提取虚方法，返回该条目包裹的消息列表（`IReadOnlyList<Message>`）。上下文容器通过此统一方法提取所有条目的消息，多态调用基类方法，不按子类类型分别判断。
_Avoid_: 把消息称为条目、把条目称为消息

**上下文操作（Context Operation）**：
上下文操作容器持有的操作类，包括容器条目注入、替换、删除、插入等。构建方法在方法内注入操作类，不直接修改容器条目或消息。操作类是抽象基类，具体子类表达不同编辑动作。

**上下文构建机制（Context Build System）**：
编排整个构建流程的机制（System）。流程：1.读取上下文贡献者注册表 → 2.按构建优先度排列所有上下文贡献者 → 3.链式调用贡献者的 Build 方法（第一个贡献者收到空白操作容器，每个贡献者的返回值作为下一个的输入参数）→ 4.构建完整操作容器后，机制从操作类应用生成上下文容器（容器条目列表）→ 5.转接器把上下文容器转接为 LLM API 请求格式。

**上下文转接器（Context Adapter）**：
静态工具类（不继承 `SystemBase`），方法接收 `Agent` 参数。把上下文容器的容器条目列表转接为 `AiRequest`。职责：从 `ContextContainer` 提取 `IReadOnlyList<Message>`（协议折叠、格式转换）+ 从 `ToolRegistrySystem` 拉取可见工具（已注入 layer 参数）+ 从 `AiServiceModule` 取 `RequestOptions` → 组装 `AiRequest`。是 `ContextContainer` 到 `AiRequest` 的唯一转换器，聚合多个数据源。`ContextBuildSystem` 负责构建容器（贡献者链式调用），`ContextAdapter` 负责转接为请求——职责分离。

**协议折叠**：
`ContextAdapter` 负责把 `ContextContainer` 的 1+2N 消息转为 OpenAI 兼容协议：call 消息折叠进 assistant 消息的 `ToolCalls`（call 消息本身不输出），result 消息保留并设置 `ToolCallId`。`ConversationRecord` 子类的 `ToMessage()` 只产出消息本身的数据，协议折叠由 `ContextAdapter` 统一负责。骨架阶段直接写死 OpenAI 兼容格式。

**消息片段拼接**：
`Message.Fragments` 是片段的有序集合，client 实现把 `Message` 转为 API 请求格式时，按顺序拼接所有 `Fragment.Content` 为单个 string（多 Fragment 间以 `\n\n` 分隔，`string.Join("\n\n", fragments.Select(f => f.Content))`）。DeepSeek/OpenAI 的 `content` 字段是单个 string，拼接保持片段顺序。多 Fragment 消息来源：`ConversationModule.Build` 将连续 `UserInputEntry` 合并为一条 user 消息（多 Fragment，`\n\n` 分隔）。

**消息双 ID**：
消息持有两个 ID：
- **数据层 ID**（归档级稳定）：由 owner 模块维护，用于工具引用、归档、遮罩定位。如 ConversationModule 的 entry 有持久 EntryId。
- **构建 ID**（单次构建持久）：由上下文容器临时分配，用于构建期间模块间引用定位。构建结束丢弃。

两者不冲突。数据模块在构建方法中把自己的容器条目注入操作容器时，最终上下文容器分配临时构建 ID；但条目包裹的消息在模块里仍有持久数据层 ID。压缩工具引用的是模块里的数据层 ID，不是容器的临时构建 ID。

**上下文容器分段**：
上下文容器内维护分段结构。容器条目注入时指定目标分区，分区内条目按注入顺序排列，分区间按分区标识的约定顺序排列。分区不再是模块的固定属性——模块可以注入到任意分区。高优先度模块的编辑操作可跨分区引用（通过构建 ID 定位条目）。分区内不排序，只需保证对话历史模块按顺序注入条目。

## 上下文贡献者

**上下文贡献者（Context Contributor）**：
模块可继承的接口，含构建方法。构建方法接收上下文操作容器和构建上下文，返回编辑后的操作容器。上下文构建机制链式调用所有贡献者的构建方法：第一个贡献者收到空白操作容器，每个贡献者的返回值作为下一个的输入。继承接口的模块用特性声明构建优先度（int）。
_Avoid_: 上下文提供者（context provider，此名已用于提示词加载边界）

**构建优先度（Build Priority）**：
模块用特性声明的 int 值，决定构建方法在管线中的执行顺序。按升序执行，同优先度按注册顺序。纯优先度排序，不引入显式依赖声明。三层分类：100（注入条目/条目列表）、200（record/片段注入）、300（后处理如遮罩）。操作优先级决定 Build 方法执行顺序，与消息排序（由 section 顺序决定）无关。
_Avoid_: 分区（partition，旧架构概念，被构建优先度取代）、把操作优先级与旧项目的消息排序优先级混淆

**构建上下文（Build Context）**：
构建方法执行时提供的共享环境，直接持有模块引用字段（固定字段，非查询接口）。构建方法从字段直接访问所需模块。只能包含模块引用，不包含裸值或非模块对象。持有 `SectionOrder`（`IReadOnlyList<string>`）字段，硬编码为旧项目 `ContextPartition` 枚举顺序对应的 section 名列表，供 `ContextContainerBuilder` 确定 section 遍历顺序。
_Avoid_: 遮罩上下文（mask context，旧架构概念，被构建上下文取代）

**Section 顺序硬编码**：
`BuildContext.SectionOrder` 硬编码在 `BuildContext.DefaultSectionOrder`。`InjectOperation` 必须指定 section，若 section 不在 `SectionOrder` 中则抛异常（LLM 注意力机制要求严格顺序，特别是首位）。排列按[前缀区](#前缀区prefix-zone)/[中间区](#中间区middle-zone)/[末尾区](#末尾区tail-zone)三区组织（2026-08-19 起，见 `grill/context-section-ordering/`）。

**前缀区（Prefix Zone）**：
section 排列的第一区，放**会话内稳定**内容——永久稳定项（system/instruction/delegation-workflow/context-prompt/goal）、变化罕见的[参考区](#参考区reference-zone)（skill/记忆/提示词片段缓存）与 `document`（失效文件窗口）+ 追加式[长期对话历史](#长期对话历史long-term-conversation)。参与前缀缓存，缓存命中点 = 长期对话历史末尾（追加式增长点）。高频变化内容（hard-info-table、phase、workspace 顶层内容列表）不得放入本区——更新即前缀断裂、缓存全失。
_Avoid_: 把 hard-info-table/phase/workspace 顶层内容列表放入前缀区（压缩锚点/阶段切换/文件增删会变化）

**中间区（Middle Zone）**：
section 排列的第二区，放会话内可能变化的内容（hard-info-table、phase、role 提示词、workspace 环境信息、delegation 汇报、inquiry、review-input）。不参与前缀缓存，位于长期对话历史之后，处于 LLM 注意力低谷，变化不破坏前缀缓存。中间区**最后**为低频文档（doc-location、plan）。
_Avoid_: 把变化内容放入前缀区或末尾区

**末尾区（Tail Zone）**：
section 排列的第三区，只放[最新对话](#最新对话latest-conversation)。LLM 注意力最强处，贴合模型对话历史后置习惯（doc-location/plan 已下移到中间区最后，不再占用末尾强注意力区）。
_Avoid_: 把最新对话以外的变化内容大量堆入末尾区（挤占注意力）

**参考区（Reference Zone）**：
`reference` section——放稳定缓存的参考内容（skill 内容、记忆、提示词片段），经[注入缓存](#注入缓存injection-cache)缓存、变化概率低（用户编辑/卸载时才变）。位于前缀区，`goal` 之后、`document` 之前。
_Avoid_: 把高频变化内容放入参考区；与 `hard-info-table`（压缩锚点专用）混淆

**长期对话历史（Long-term Conversation）**：
对话历史按长度双阈值分流后的**永久区部分**（最新对话段以外的全部对话），注入前缀区末尾。追加式增长点即前缀缓存命中点。
_Avoid_: 长期对话（口语，歧义）

**最新对话（Latest Conversation）**：
对话历史按长度双阈值分流后的**最新段**（注入末尾区），长度 = `min(阈值2, max(0, L-阈值1))`；其余注入长期对话历史。阈值1=4000 字（永久区最小保留，早期对话全放前缀区命中 100%）、阈值2=500 字（后置区最大长度，注意力强化）。以条目为切分单位，从末尾向前贪婪累计。
_Avoid_: 最近对话（口语）、最新 N 条（固定条数实现，勿混）

## 片段与消息密封

**片段与消息密封**：
`Fragment` 和 `Message` 不再允许继承，变为纯数据值。原来附着在它们上的元数据（错误标记、遮罩标记、OwnerRoleId 等）全部移到 owner 模块上。片段/消息持有 owner 反向引用指向注入它的模块。

**owner 反向引用**：
owner 引用类型为 `IModule` 基接口（弱类型，需要时模块自行强转）。owner 和消息一起注入——消息注入到上下文容器时，owner 引用随之设置。模块创建片段/消息时不设置 owner，注入时由容器设置。

**元数据迁移映射**：
- `Fragment.IsError` / `Fragment.ErrorInfo` → owner 模块维护错误标记表（如 `Dictionary<Fragment, ErrorInfo>`）
- `Fragment.IsMasked` → 不再需要（遮罩变为高优先度模块的编辑操作）
- `ConversationEntry.OwnerRoleId` → owner 模块（ConversationModule）维护 entry→Role 映射
- `Message.Priority` → 由构建优先度 + 插入顺序决定，不再作为消息字段

**统一操作途径**：
上下文贡献者的构建操作统一了"贡献消息"和"遮罩投影"两个概念。低优先度模块插入消息，高优先度模块可修改/删除/替换前面模块插入的消息。不再有独立的全局遮罩管线。

## 上下文贡献者注册

**上下文管理模块作为上下文贡献者注册表**：
上下文管理模块本质上是"上下文贡献者注册表"——维护哪些模块对上下文有贡献的注册表，条目就是上下文贡献者模块。`ContextBuildSystem` 必须通过 `ContextManagerModule.GetContributors()` 获取贡献者列表，不直接从 `Agent.GetModules<IContextContributor>()` 查询。

**注册三要素**：
- **继承上下文贡献者接口** = 模块具备贡献上下文的能力
- **特性标记**（如 `[ContextContributor]`）= 模块声明自己要参与上下文构建
- **注册到上下文管理模块** = 模块实际被纳入上下文构建管线

注册的前提是有特性标记，有特性标记的前提是继承了接口。三者都满足才参与上下文构建。上下文管理模块在注册时校验特性标记 + 接口继承，不满足则拒绝注册。注册是显式行为，不做自动扫描注册。

**等价关系**：
注册到上下文管理模块 = 声明自己是上下文贡献者。上下文管理模块只接受实现了上下文贡献者接口且带特性标记的模块注册。不贡献上下文的普通模块注册到 agent 容器或其他注册维护模块，不注册到上下文管理模块。

## 对话历史数据模型

**ConversationModule（对话历史模块）**：
核心模块，持有 `List<ContainerEntry>` 扁平列表（对话历史数据载体）。默认加入 `AgentOptions`（agent 直接引用）。实现 `IContextContributor`，构建方法遍历条目列表注入到操作容器。`ReplyParseSystem` 附着其上，由 agent 核心流程机制（流程链路）调用。
_Avoid_: 对话模块（conversation module，口语化，正式名为 ConversationModule）

**测试上下文贡献者模块（TestContextContributorModule）**：
测试用普通模块，实现 `IContextContributor`，用 `[ContextContributor(priority)]` 标注，注入测试用消息（如系统提示词）到上下文容器。用于验证上下文构建管线和贡献者链式调用。位于测试项目 `TestHelpers/` 目录。

**上下文条目类（Context Entry）**：
对话历史的基本单元基类。ConversationModule 持有 `List<上下文条目类>` 扁平列表。
_Avoid_: 对话条目（conversation entry，旧架构概念，被上下文条目类取代）

**解析结果类（Parse Result Entry）**：
继承上下文条目类（`ContainerEntry`），是**消息容器条目**。每次 LLM 回复时构建，封装一次回复的 1 条助手消息 + 2N 条 tool 消息（call + result 配对，共 1+2N 条 `Message`）。内部持有 `AssistantRecord?` + `Dictionary<string, (ToolCallRecord Call, ToolResultRecord? Result)>`（key = ToolCallId），不持有 `List<ConversationRecord>`。`ToMessages()` 产出 1+N+N 顺序（先 1 条 assistant，再所有 call，再所有 result——避免交错导致 `FoldMessages` 丢弃 call 2+）。由 `ReplyParseSystem` 在 LLM 回复后创建并追加到 `ConversationModule`。工具调用记录和结果作为独立 `Message` 放在此条目内，不分别作为条目。

**用户输入类（User Input Entry）**：
继承上下文条目类。作为 `UserRecord` 的薄层包装，持有单个 `UserRecord`，`ToMessages()` 返回单条消息列表。

**上下文注入条目（Context Injection Entry）**：
继承上下文条目类的独立条目类型，包裹单个 `UserRecord`（author=user、`OwnerRoleId` 即 ownerID），承载非对话轮次的注入内容（如委托/汇报、skill 窗口）。与用户输入类同构但语义独立：构建时由模块直接注入（不存入 `ConversationModule._entries`、不持久化），不参与连续 UserInputEntry 合并；ownerID 在写入/创建时快照（不随 role 切换漂移）。由上下文后处理模块（`RecordPostProcessModule`）按[通用 Role 可见性机制](../CONTEXT-delegation.md)与对话历史统一过滤。
_Avoid_: 用户输入类（语义是用户真实输入）、SingleMessageEntry（通用单消息包装，无 ownerID 可见性语义）

**对话历史注入**：
ConversationModule 作为上下文贡献者，构建方法遍历上下文条目列表按序注入到上下文容器。解析结果类内部已保证 1+2N 协议合规顺序，注入时无需额外折叠。协议合规责任在解析结果类，容器保持通用。

**模块内部分类 vs 容器内 sealed+标签**：
消息的分类（如 `ToolCallRecord`/`ToolResultRecord`/普通助手消息/用户消息）**仅存在于对话历史模块内部**——这是模块的数据模型，模块用 `ConversationRecord` 子类区分不同消息类型并存储额外字段。
构建上下文时，对话历史模块作为上下文贡献者注入操作类到操作容器，上下文构建机制执行操作后得到上下文容器。**容器内的 `Message` 是 sealed 纯数据值，不再有子类分类**，此时用**标签（`Tags`）**表达消息类型区别（如 `"tool_call"`/`"tool_result"`/`"assistant"`/`"user"`）。
即：模块内部用 `ConversationRecord` 子类（强类型、额外字段），容器内用 sealed `Message` + 标签（统一类型、标签区分）。模块注入时负责把内部 `ConversationRecord` 子类转换为 sealed `Message` + 设置标签。

**ConversationRecord（对话记录）**：
`ConversationModule` 内部的消息基类，与容器内 sealed `Message` 区分。继承体系：
```
ConversationRecord (抽象基类，模块内部)
├── AssistantRecord     (助手消息记录)
├── UserRecord          (用户消息记录)
├── ToolCallRecord      (工具调用记录，含 ToolCallId/FunctionName/ArgumentsJson)
└── ToolResultRecord    (工具结果记录，含 ToolCallId/ResultJson/IsError)
```
- `ConversationRecord` 子类是模块内部数据模型，不继承 sealed `Message`
- 注入时 `ConversationModule` 负责把 `ConversationRecord` 子类转换为 sealed `Message`（提取公共字段 + 设置 `Tags` + 工具特有字段序列化）
- Id 生成规则：`AssistantRecord.Id = {BuildId}#assistant`、`UserRecord.Id = {BuildId}#user`、`ToolCallRecord.Id = {BuildId}#call-{ToolCallId}`、`ToolResultRecord.Id = {BuildId}#result-{ToolCallId}`、`Fragment.Id = {Record.Id}#f0`

**CreatedAt（生成时间戳）**：
`ConversationRecord` 基类持有的只读属性 `DateTime CreatedAt`，记录该对话记录的实际生成时刻（UTC）。运行时构造传 `DateTime.UtcNow`，读档恢复归档值（旧归档无该字段时回退 `DateTime.MinValue`）。是 UI 展示消息时间戳的数据来源；区别于"归档时间"（`LastArchivedAt`）与"刷新/渲染时刻"。
_Avoid_: 更新时间戳、渲染时间戳（均指 UI 侧 `DateTime.Now` 投影，非内核生成时间）

**tool result 异步连接**：
LLM 回复解析时，tool call + pending result 占位直接写入解析结果类（`ParseResultEntry`）。`ReplyParseSystem` 为每个 tool_call 创建 `ToolCallHandle`（内含 TCS + 超时 CTS），注册到 `ToolRegistryModule._layers`。`ToolExecutionSystem` fire-and-forget 执行工具后通过 `Handle.TCS.SetResult` 投递 `ToolResult`，更新 `ToolResultRecord`（pending→final），阻塞 layer 所有 Handle 完成时投递 `LayerCompleteSignal`（ADR 0026）。`RunFlowSystem` 收到信号后检查 `_isFlowIdle` 判定是否触发新一轮。工具完成后 `ToolResultRecord` 更新到 `ParseResultEntry`，阻塞 layer 完成触发下一轮流程。详见 `Tools/CONTEXT.md` 和 `Systems/CONTEXT.md`。

## 压缩投影

**压缩投影（Compression Projection）**：
上下文压缩机制中，对单条对话记录的上下文视图变换指令。存储在 `CompressionModule` 的投影记录列表中，Build 时按双行为模型执行：CompressionRole 追加投影条目供对照，原 Role 应用投影（替换/删除记录内容）。投影只改上下文视图，不改 `ConversationModule` 原始数据。
_Avoid_: 压缩记录（歧义）、压缩操作（过于宽泛）

**压缩投影动作（Compression Projection Action）**：
投影的类型枚举。现有四种：`ReplaceWithSummary`（替换为摘要文本）、`ReplaceWithVerbatimCriticalInfo`（替换为原文关键信息摘录）、`ReplaceWithEmpty`（从上下文视图中移除）、`CoveredByAnchor`（被锚点覆盖，引用另一个 `ReplaceWithSummary` 投影）。

**锚点（Anchor）**：
`ReplaceWithSummary` 投影的别称，在被覆盖投影（`CoveredByAnchor`）中通过 `AnchorProjectionId` 引用。一个锚点可覆盖多条记录（跨 turn），被覆盖的记录从上下文视图中移除。锚点助手消息的内容被替换为摘要文本。

**直接删除（Direct Delete）**：
压缩工具的直接数据突变操作--从 `ConversationModule.Entries` 中实际删除对话记录（非投影）。与压缩投影（只改上下文视图）正交：投影是视图变换，直接删除是数据删除。仅 CompressionRole 可执行，经 `RequireActiveCompressionContext` 权限校验。删除后归档不包含该记录，不可恢复。
_Avoid_: 彻底删除（口语化）、硬删除（Hard Delete，暗示有软删除对应物）

**Tool 语义日志（Tool Semantic Log）**：
锚点覆盖 tool 调用记录时，记录被覆盖 tool 调用语义的 JSON string 数组。每个数组元素是一条 tool 调用的语义描述文本（如 `"WriteFile a.cs - 创建主程序"`）。存储在锚点投影上，Build 时呈现为伪装 Tool 记录。CompressionRole 可通过编辑工具增删改日志条目。
_Avoid_: 工具日志（过于宽泛）

**伪装 Tool 记录（Disguised Tool Record）**：
Build 时在锚点助手消息的 `ParseResultEntry` 中生成的非真实 ToolCall/ToolResult 对。承载 Tool 语义日志，格式为 JSON string 数组。agent 看到的结构仍是"助手消息 -> tool call -> tool result"，但内容是压缩后的语义摘要，不是真实工具调用。用于在压缩后保持 agent 的工具调用心智模型。

## 记忆系统

**记忆系统（Memory System）**：
第四种框架托管的文档系统（与 CONTEXT、需求/实现文档、工作区文档正交），存储于 `.ams/memory/`（与 `.ams/archives/` 平级），常驻磁盘、与 agent 归档/读档解耦，同工作区共享。由两类记忆构成：日志记忆 + 工作记忆，两者通过共享 memoryId 一对一映射成对。
_Avoid_: 经验（experience）、任务知识库（KB，专指 grill 知识库）、链表（记忆间无链表引用关系）

**日志记忆（Log Memory）**：
记忆的一种，记录一个相对完整的任务。JSON 格式，携带时间戳 + 标题 + 四要素（需求/实现/过程/结果）。与工作记忆共享 memoryId 一对一映射（一个日志记忆对应一个工作记忆，同目录成对存放）。
_Avoid_: 任务日志、日志（过于宽泛）

**工作记忆（Work Memory）**：
记忆的一种，记录任务的流程，由上下文管理者生成。未提交时工作记忆 = **记忆锚点列表**；提交后**退化为静态文本**（已剥离任务的摘要沉淀，不再可编辑）。与日志记忆共享 memoryId。
_Avoid_: 流程记录、过程文档

**记忆锚点（Memory Anchor）**：
工作记忆（未提交）中的锚点条目，每条 = { 概括文本, coveredRecordIds[] }。由 CreateMemoryAnchor 工具生成：对已完成任务区段的对话历史条目创建锚点，同时标记这些条目为待删除。**与压缩投影体系的"锚点"（ReplaceWithSummary 投影）完全解耦**——不创建投影，待删除信息承载于锚点条目本身。DeleteMemoryAnchor 删除锚点（移除条目 + 解除覆盖标记）。提交记忆后锚点列表合并为静态文本，coveredRecordIds 在物理删除后丢弃。
_Avoid_: 记忆锚（口语）、锚点（专指压缩投影锚点，勿混淆）

**上下文管理者（Context Manager Role）**：
原压缩 Role（CompressionRole）更名扩展，内部委托目标 Role。承担记忆维护 + 现有压缩双职责。只经内部委托执行，原 role 仅接触触发工具与汇报，不侵入原 role 思维链。
_Avoid_: 压缩者（compression role，旧名）、上下文压缩者

**上下文维护（Context Maintenance）**：
上下文管理者经内部委托执行的完整流程，含两大板块：记忆维护阶段 + 现有压缩阶段。触发工具为 RequestContextMaintenance（原 RequestContextCompression 更名扩展），agent 一段工作完成后自主调用或框架自动触发（自动触发未实现）。
_Avoid_: 上下文压缩（旧名，专指现有压缩阶段）

**记忆维护阶段（Memory Maintenance Phase）**：
上下文维护委托的第一阶段：划分任务区段 → 对已完成文件级任务逐个生成日志记忆 + 工作记忆 → 标记待删除 → 提交记忆 → 循环，直到无剩余已完成任务，随后进入现有压缩阶段。
_Avoid_: 记忆阶段（口语）、记忆生成阶段（过于局部）

**现有压缩阶段（Existing Compression Phase）**：
上下文维护委托的第二阶段：对剥离已完成任务后剩余的上下文（简单任务/日常沟通/被压缩过的记忆/未完成任务）做锚点式投影压缩，复用现有压缩流程（投影/锚点/语义日志/硬信息表），最后 SubmitReport。
_Avoid_: 压缩阶段（口语，与记忆维护阶段混淆）

**任务区段（Task Segment）**：
上下文管理者依据对话内容语义划分的任务单元（按"用户意图变化"划分）。文件级任务区段生成记忆，小于文件级（单函数小改、单文件局部微调、纯对话/查询）不新建记忆。
_Avoid_: 任务段（口语）

**待删除条目（Pending Deletion Entry）**：
已被记忆锚点覆盖、等待提交记忆时物理删除的对话历史条目。待删除信息承载于**记忆锚点条目的 coveredRecordIds**（不创建压缩投影）。DeleteMemoryAnchor 可解除覆盖标记。提交记忆时一次性物理删除。
_Avoid_: 删除标记（口语）、待删条目

**提交记忆（Commit Memory）**：
上下文管理者工具。从当前记忆锚点列表解析全部 coveredRecordIds 物理删除对话历史 + 清除上下文维护 role 自身对话记录 + 工作记忆从锚点列表退化为静态文本 + 记忆模块标记已提交并自动注入（管理者和原 role 均可见），然后保持 role 不变驱动下一轮上下文维护循环。不再遍历压缩投影（阶段二现有压缩的投影归 SubmitReport 后既有清理流程）。
_Avoid_: 提交（过于宽泛，与 SubmitReport 混淆）

**记忆元数据（Memory Metadata）**：
日志记忆的展示内容，即标题 + 需求/实现/过程/结果四要素。由 CreateLogMemory 工具的入参（标题 + 四要素）直接构成。记忆模块 Build 时注入日志记忆（元数据）+ 工作记忆成对内容。
_Avoid_: 记忆摘要（摘要指工作记忆的压缩产物）

**记忆窗口化（Memory Window）**：
对记忆 index 的窗口化加载方式——index.md 从简（标题 + 一句话摘要），agent 列出记忆时窗口化加载，据索引调用 ReadMemory 读详情。
_Avoid_: 记忆浏览（口语）

**卸载记忆（Unload Memory）**：
从当前 agent 上下文窗口卸载记忆（停用对应记忆模块，Build 时跳过），记忆文件保留。
_Avoid_: 删除记忆（删除指物理删除文件）

**记忆模块（Memory Module）**：
每记忆一个模块实例（模仿 FileWindowModule 模式），CreateLogMemory 创建并注册（未提交状态）。模块持有记忆引用（memoryId）+ 记忆根目录，经 [注入缓存](#注入缓存injection-cache) 注入日志记忆 + 工作记忆成对内容。**提交记忆**（CommitMemory）时标记为已提交并注入——对上下文管理者与原 role 均可见；可见性以"提交"为状态转换点。UnloadMemory 停用/删除实例（文件保留）。跨 role 切换保留，不被对话清理波及；归档仅持久化引用（memoryId+memoryRoot）+ 缓存内容（磁盘记忆文件为唯一权威源），读档后缓存非空时直接注入。
_Avoid_: 记忆窗口（窗口专指 FileWindowModule）

**注入缓存（Injection Cache）**：
注入模块（如 SkillModule、MemoryModule）的中间缓存层——模块字段（内存态，随模块归档持久化），承载注入正文副本。源（skill 文件/MCP Prompt/记忆磁盘文件）是权威；缓存为空（首次）或 [缓存失效](#缓存失效cache-invalidation) 置位时从源拉取文本建立缓存，后续 build 用缓存注入不再访问源。用户可经 [外部可编辑接口](../Editing/IExternallyEditable.cs) 修改缓存内容而不动源；编辑不回写源，失效重建回归源。
_Avoid_: 缓存（过于宽泛）、缓存副本

**缓存失效（Cache Invalidation）**：
注入模块的失效标记（bool 字段，经 [外部可编辑接口](../Editing/IExternallyEditable.cs) 快照暴露 + 随模块归档持久化）。勾选后下次 build 从源重新拉取文本并重建 [注入缓存](#注入缓存injection-cache)，随后**自动清除标记**。除非用户手动标记，缓存不自动重建（源文件被外部修改也不自动失效）；重建后必自动清除。
_Avoid_: 缓存过期（时效性语义）、失效缓存

## 拓展输入模态

**拓展模态管理器接口（Extended Modality Manager Interface）**：
在 [上下文管理模块](#上下文管理模块contextmanagermodule)（ContextManagerModule）处注册的新接口（区别于 [上下文贡献者](#上下文贡献者接口icontextcontributor)），用于模态专属内容的上下文贡献。实现者通常为模态上下文模块（如 `ImageContextModule`/`AudioContextModule`，类似 `FileWindowModule` 的动态创建模块）。[上下文构建机制](#上下文构建机制contextbuildsystem) 在完成现有文本贡献者链式 Build 后，调用所有已注册拓展模态管理器的 Build 方法，每个返回一个 [拓展模态条目](#拓展模态条目extendedmodalityentry)。

**拓展模态条目（Extended Modality Entry）**：
[容器条目](#容器条目container-entry) 的子类，承载模态专属数据（如图片/音频的原始 `byte[]` + MIME 类型）。由"加载图片/音频"工具创建对应的模态上下文模块后，在上下文构建第二阶段由模态管理器 Build 方法产出。与 `FileWindowModule` 的 [模块化工具结果](../CONTEXT.md) 模式一致--工具返回文本结果给 LLM，实际模态数据保留在模块/条目中。[上下文转接器](#上下文转接器context-adapter) 对拓展模态条目特殊处理：协议折叠时只在请求体中保留占位空白 message，实际数据放入 [模态注册表](../AiService/CONTEXT.md)。

**占位 message（Placeholder Message）**：
[上下文转接器](#上下文转接器context-adapter) 协议折叠时为 [拓展模态条目](#拓展模态条目extendedmodalityentry) 在请求体中保留的空白 message，标记该位置需要填充模态内容。模态模块在创建时生成 GUID，phase 1 注入占位 message 时携带该 GUID，phase 2 返回的拓展模态条目也携带同一 GUID。[上下文转接器](#上下文转接器context-adapter) 通过 GUID 匹配占位 message 与数据条目，将数据移入 [模态注册表](../AiService/CONTEXT.md)，保留占位 message（含 GUID）在请求体中。AI 服务 client 的 [模态接口](../AiService/CONTEXT.md) 方法通过 GUID 在 message 列表中查找对应占位并替换为符合服务商协议的 message。
