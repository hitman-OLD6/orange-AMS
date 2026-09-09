# AI 服务机制术语表

AMS 架构中 AI 服务机制的术语定义。涵盖 AiService/IAiServiceClient/AiServiceManager 三层架构、两阶段反序列化、ApiRequestSystem/AiServiceSelectionSystem、关键词路由、缓存优先、路由令牌、硬错误降级、重试分层、AiResponse/AiUsage 等。AI 服务机制相关类使用 `Orange.Ams.AiService` 子命名空间。

## 三层架构

**AI 服务（AiService）**：
框架内独立功能单元，封装单个 API 服务商的连接硬逻辑--持有 `IAiServiceClient` 实例（服务商适配器）+ quality/cost 参数 + 重试逻辑。AI 服务不是模块，是框架级基础设施对象，生命周期与 agent 无关。成员：`ServiceId` + `Quality`（1-10）+ `Cost`（1-10）（构造时固定）+ `IAiServiceClient`（构造时固定）。`SendAsync(AiRequest request, AiRetryPolicy retryPolicy, CancellationToken ct)`--`retryPolicy` 每次请求传入（从 `AiServiceModule.RetryPolicy` 取），因 `AiService` 是框架级共享对象，不绑定 agent 级配置。重试逻辑：捕获 `Transient` 类型的 `AiServiceException` 按策略重试同服务，重试耗尽后抛出 `AiServiceException`（`IsRetryExhausted=true`）；`ServiceUnavailable`/`GlobalFatal` 直接抛出不重试。`SendAsync` 在 client 返回后覆盖设置 `response.UsedServiceId = ServiceId`。
`SendStreamAsync(AiRequest request, AiRetryPolicy retryPolicy, CancellationToken ct) -> IAsyncEnumerable<AiStreamChunk>`--内部创建 Channel 包裹 client 的 IAsyncEnumerable + 流前/流中 Transient 重试逻辑（流中重试前先写 `Reset` chunk 让消费端清空已显示内容，再重新请求从头输出；重试耗尽后传播异常）。Done chunk 写入 Channel 前设置 `FinalResponse.UsedServiceId = ServiceId`（与非流式路径权属一致）。
_Avoid_: AI 提供者（ai provider）、模型连接（model connection）

**AI 服务客户端（IAiServiceClient）**：
服务商适配接口（纯协议层），替代 SK `IChatCompletionService`（ADR 0013）。职责：发送 API 请求 + 翻译服务商特有异常为 AMS 硬错误分类。不持有重试逻辑（重试由 `AiService` 统一实现）。成员：
- `ProviderName`（`string` 属性，如 `"deepseek"`/`"openai"`/`"anthropic"`，用于 provider->client 映射）
- `Initialize(JsonElement config, string apiKey)`（方法，两阶段反序列化的第二阶段。无参构造函数由 manager 反射创建实例后调用，client 自行从 `config` 读取服务商特有字段）
- `SendAsync(AiRequest request, CancellationToken ct) -> AiResponse`（方法，发送请求并返回响应，失败时抛 `AiServiceException`）
- `SendStreamAsync(AiRequest request, CancellationToken ct) -> IAsyncEnumerable<AiStreamChunk>`（方法，流式发送请求，逐步 yield chunk。默认接口方法抛 `NotSupportedException`，不支持流式的 client 无需显式实现）
每个服务商一个实现类（如 `DeepSeekChatClient`），无参构造函数 + `Initialize` 两步式创建。
_Avoid_: AI 连接器（ai connector，此名口语化，正式名为 IAiServiceClient）

**AI 服务管理器（AiServiceManager）**：
框架内管理所有已注册 AI 服务的容器与调度入口。持有 AI 服务注册表 + [令牌映射表](#令牌映射表tokenmappingtable)，提供 AI 服务的注册、查询与**内部托管分配**。是 AI 服务的唯一注册表。框架级对象，非模块。构造函数仅做轻量工作（扫描 `[AiServiceProvider]` 特性建立 provider->client 类型映射，不碰文件系统）。程序入口显式调用 `LoadFromDirectory(amsRoot)` **递归**加载 `<AmsRoot>/ai-services/` 下全部 `*.json`（跳过[扫描例外区](#扫描例外区disable-目录)），逐个解析注册。维护每个服务的可用性状态（`Available`/`CoolingDown`/`PermanentlyUnavailable`），`ApiRequestSystem` 降级时调用 manager 的 `SetCooldown`/`SetPermanentlyUnavailable`，[可用服务池](#可用服务池availableservicepool) 枚举时自动检查冷却恢复。状态是跨请求持久化的。`ApiRequestSystem` 是发送决策者，manager 是分配+状态存储。
_Avoid_: AI 服务注册表（ai service registry，此名专指管理器内部数据结构）

**AI 服务提供者特性（AiServiceProviderAttribute）**：
类级特性，标注 `IAiServiceClient` 实现类，声明其 provider 名称（如 `[AiServiceProvider("deepseek")]`）。`AiServiceManager` 启动时反射扫描已加载程序集中所有标注此特性的类，建立 provider->client 类型映射，不创建实例。`IAiServiceClient.ProviderName` 属性仍保留供运行时查询，值与特性一致。与 AMS 已有特性标注模式一致（`[ToolFunction]`/`[ToolParameter]`）。

**AI 服务管理器 API 可见性**：
`AiServiceManager` 公开 API 分两层：
- `public`：`AiServiceManager()`（构造，扫描 provider 类型）+ `LoadFromDirectory(amsRoot)`（加载 json）+ `Register(serviceId, client, quality, cost)`（手动注册，测试用）+ `ServiceCount`（属性）+ `GetServiceInfo(serviceId)`（查询）。供程序入口和诊断用。
- `internal`：`GetAvailableServices()`（查询[可用服务池](#可用服务池availableservicepool)，自动检查冷却恢复）+ `SetCooldown(serviceId, duration)`（设置冷却）+ `SetPermanentlyUnavailable(serviceId)`（标记永久不可用）+ `AcquireToken(roleId, agentId, keyword, cachePreferring, requiredModalities)`（申请[路由令牌](#路由令牌routingtoken)：按[关键词](#关键词routingkeywordroutingkeyword)选服务、建立映射、独占/非独占）+ `GetServiceByToken(token)`（查令牌对应服务）+ `TouchToken(token)`（滑动窗口重置计时）+ `RemoveToken(token)`（删除令牌映射）。状态管理是 `ApiRequestSystem` 专属职责，外部不应直接操作。

## AI 服务配置

**扫描例外区（disable 目录）**：
`ai-services/` 目录树内名为 `disable` 的子目录，[AI 服务管理器](#ai-服务管理器aiservicemanager) 递归扫描时**跳过**。存放被禁用的服务 json（顶层禁用服务移入 `ai-services/disable/`，子目录禁用服务移入 `ai-services/{子目录}/disable/`）。禁用 = 移动文件到对应 `disable/` 子目录（非删除，保留 apiKey 等字段），恢复 = 移回原目录。供 UI 编辑面板与手动文件操作共用同一约定。
_Avoid_: 禁用目录（disabled dir）、黑名单目录

**AI 服务重载（原地重建）**：
`AiServiceManager` 在现有实例上清空服务池后重新递归扫描加载的操作（非替换 manager 实例）。已引用该实例的 agent 自动生效；已发出的请求走旧 client 继续完成，后续请求走新注册服务。**失败保留旧配置**——先扫描构建新服务集，成功才清空替换；扫描抛 [AI 服务未配置异常](#ai-服务未配置异常aiservicesnotconfiguredexception) 时保留旧服务池并报告错误，不破坏运行。重载同时清空冷却状态与[令牌映射表](#令牌映射表tokenmappingtable)。
_Avoid_: 服务刷新（service refresh，泛指）、实例替换（instance replacement，已被否决）

**AI 服务配置（两阶段反序列化）**：
`ai-services/` 下各 `*.json`（递归，含子目录）采用两阶段反序列化：
1. **通用字段**（manager 解析）：`serviceId`（服务唯一标识）+ `provider`（类型标识，映射到 `IAiServiceClient` 实现的 `ProviderName`）+ `quality`（质量评分，1-10）+ `cost`（成本评分，1-10）+ `apiKey`（API 密钥，直接放 json）。manager 提取这些字段后，根据 `provider` 反射查找 client 实现类型并创建实例。
2. **服务商特有字段**（client 解析）：manager 把原始 json 节点（`JsonElement`，只读）+ 已提取的 `apiKey` 交给 client 实例的 `Initialize(JsonElement config, string apiKey)` 方法，client 自行读取 endpoint/model/服务商特有参数。服务商特有字段不污染通用配置，`AiRequestOptions` 只含通用请求参数。
_Avoid_: providerOptions（自由字典方案，已被两阶段反序列化取代）

**AI 服务静态默认实例（AI Service Static Default Instance）**：
每个 `IAiServiceClient` 实现类内部持有一个静态默认实例（`public static XxxChatClient Default { get; }`，模仿 `OrangeAppConfig.Default` 模式），存放该服务的默认配置值（endpoint/model/enableThinking 等服务商特有字段）。默认值单一来源：`Initialize` 中 config 缺失字段时回退到 `Default`，消除"字段初始化器 + Initialize 兜底"双处硬编码。静态实例构造无副作用（不创建 `_httpClient`）。client 通过 `GetDefaultConfig()`（接口方法，默认实现返回空 `JsonObject`）导出特有字段默认值，供 manager 生成占位配置文件。
_Avoid_: provider 默认配置（泛指，正式名为静态默认实例）

**占位配置文件（Placeholder Config File）**：
框架初始化 `LoadFromDirectory(amsRoot)` 时，若 ai-services 目录不存在或为空（无 `*.json`），自动新建/补齐目录并为所有已注册 provider 生成 `<provider>.example.json`（如 `deepseek.example.json`）供用户参考。内容含通用字段默认值（`serviceId`=`<provider>`、`quality`=5、`cost`=5、`apiKey`=""）+ client 特有字段默认值（经 `GetDefaultConfig()`，含端点，用户只填 apiKey 即可初步使用）。文件已存在则跳过（幂等）；生成失败仅打警告不阻塞。占位文件 apiKey 为空 → `LoadFile` 校验失败被跳过，不被注册；`_services` 为空时抛 [AI 服务未配置异常](#ai-服务未配置异常aiservicesnotconfiguredexception)。
_Avoid_: 模板文件（泛指，正式名为占位配置文件）

**AI 服务未配置异常（AiServicesNotConfiguredException）**：
框架初始化无任何有效 AI 服务时抛出的异常（预期状态，非故障），继承 `InvalidOperationException`。UI 层据此区分"AI 服务未配置"（弹专门提示窗：复用 FatalErrorWindow 的提示样式，说明已生成 `ai-services/*.example.json`、指引填写 apiKey 后重启，提供"打开 ai-services 目录"按钮，关闭即退出）与其他启动故障（红色报错窗）。

**AI 服务 ID 重复异常（DuplicateAiServiceIdException）**：
[AI 服务管理器](#ai-服务管理器aiservicemanager) 加载/重载时检测到 `serviceId` 重复抛出的异常（配置错误，非故障），继承 `InvalidOperationException`。初始化时 fast-fail 终止启动；重载时保留旧配置不中断运行。UI 层归入"其他启动故障"（红色报错窗），与 [AI 服务未配置异常](#ai-服务未配置异常aiservicesnotconfiguredexception) 区分。

## AiServiceModule

**AiServiceModule（AI 服务模块）**：
框架模块，作为框架内 AI 服务功能注入 agent 的桥接层。agent 内部只通过 AiServiceModule 访问 AI 服务能力，不直接接触 AI 服务管理器或 AI 服务实例。持有对框架内 AI 服务管理器的引用 + 请求选项 + 重试策略。`RequestOptions`/`RetryPolicy` 预定义为可运行时修改（set 可访问）。线程安全由 `ApiRequestSystem` 单线程顺序执行保证。具体成员：
- `AiServiceManager` 引用（框架全局单例，框架注入，构造时设置 readonly）
- `AiRequestOptions`（agent 级默认请求参数：Temperature/MaxTokens/TopP。默认值 `Temperature=0.7`/`MaxTokens=null`（跟随[max_tokens 覆盖链](#max-tokens-覆盖链max-tokens-override-chain)）`/`TopP=null`。可运行时修改）
- `AiRetryPolicy`（agent 级重试策略：单一 `MaxRetries=3`，所有 Transient 错误共享计数器；指数退避（基数1秒，上限60秒）；429 优先用 `Retry-After` 头；不消耗优先级；重试耗尽转降级。可运行时修改）
- `EnableStreaming`（`bool`，默认 false。启用流式路径，`ApiRequestSystem` 根据 this 选择 `SendAsync` 或 `SendStreamAsync`。可运行时修改）

附着的 System：
- `AiServiceSelectionSystem`--从 `RoleModule.RoleId` + `Agent.Id` + `AiRequest` 消息文本量构造选择参数 (roleId, agentId, textVolume)
- `ApiRequestSystem`--调用 `manager.AcquireToken`/`GetServiceByToken` 获取服务，发送请求，处理重试/降级/终止
_Avoid_: AI 服务连接器（ai service connector，此名专指 ApiRequestSystem）

**max_tokens 覆盖链（MaxTokens Override Chain）**：
`max_tokens` 请求参数的取值链，按优先级从高到低：① Agent 级 `AiRequestOptions.MaxTokens`（显式非 null）→ ② AI 服务 client 级（服务商特有字段 `maxTokens`，允许 AI 服务重写默认值）→ ③ 全局默认（32768）。语义：Agent 未显式设置时，AI 服务可声明自己的 `max_tokens` 默认值覆盖全局默认。
_Avoid_: max_tokens 兜底（口语化，指 client 硬编码 `?? 8000` 兜底，被覆盖链取代）

## 请求发送机制

**ApiRequestSystem（API 请求机制）**：
附着在 AiServiceModule 上的 System，承载"调用 manager 分配服务->发送->处理硬错误降级"的发送硬逻辑。接收选择参数 (roleId, agentId, textVolume, keyword, cachePreferring) + `AiRequest`（请求内容），循环申请/复用[路由令牌](#路由令牌routingtoken) 获取服务并尝试发送。完整流程：
1. 从 AiServiceModule 获取 RetryPolicy
2. 读 `RoleModule.RoutingToken`，无则调用 `manager.AcquireToken(...)` 申请、有则复用
3. 调用 `manager.GetServiceByToken(token)` 获取服务；若 null（映射已释放/被接管）-> 清空 token 回到步骤2
4. 尝试发送：调用 AiService.SendAsync -> 成功 -> `manager.TouchToken(token)` 滑动窗口重置计时 -> 返回 AiResponse；失败按 Category 决策（Transient 重试耗尽 -> SetCooldown + RemoveToken -> 回到步骤2；ServiceUnavailable -> SetPermanentlyUnavailable + RemoveToken -> 回到步骤2；GlobalFatal -> 框架终止）
5. 所有服务均失败 -> 抛"所有 AI 服务均已尝试并失败"异常（含 AggregateException）
`AiRequest.Options` 来源是 `AiServiceModule.AiRequestOptions`（agent 级默认值），由 `ContextBuildSystem` 构建时填充，`ApiRequestSystem` 透传不修改。降级时用循环变量 `service.ServiceId`（而非 `ex.ServiceId`）调用 `manager.SetCooldown`/`SetPermanentlyUnavailable`，因 client 翻译异常时 `ServiceId` 可能为空。
_Avoid_: AI 服务连接器（ai service connector，口语化名称，正式名为 ApiRequestSystem）

**AiServiceSelectionSystem（AI 服务选择机制）**：
附着在 AiServiceModule 上的 System，作为胶水代码直接访问各模块数据 + AiServiceModule 数据，构造选择参数 (roleId, agentId, textVolume, keyword, cachePreferring)，交给 ApiRequestSystem。roleId 从 `RoleModule.RoleId` 获取，agentId 从 `Agent.Id` 获取，textVolume 从 `AiRequest.Messages` 中所有 Fragment 文本字符数总和计算，keyword/cachePreferring 从 `RoleModule.RoleDefinition` 取（默认性价比/false）。把服务选择从提供端（框架全局）移到使用端（agent 内部各模块参与决策）。
_Avoid_: AI 服务选择贡献者（ai service selection contributor，本机制不用贡献者模式，因贡献源有限，直接作为 System 访问模块数据）

## 服务路由与缓存

**LLM 质量与成本参数**：
每个 AI 服务注册时声明的数字参数。质量（quality）反映模型能力水平，成本（cost）反映调用开销。范围 1-10（主观评分）。`AiServiceInfo` 字段：`ServiceId` + `Provider`（类型标识，供规则区分服务商）+ `Quality`（1-10）+ `Cost`（1-10）。
_Avoid_: 模型评分（model score）

**关键词（Routing Keyword，`RoutingKeyword`）**：
[角色定义](../CONTEXT.md) 声明的路由关键词，用于把请求路由到符合要求的 AI 服务（替代旧[服务评分 lambda](#服务评分-lambdaservicescoringlambda已废弃)）。四值：
- **最强（Max）**--全局（含被独占服务）质量最高者，接受废弃缓存；
- **高质量（HighQuality）**--[可用服务池](#可用服务池availableservicepool)内质量最高者；池内所有服务质量均 <5 时等效最强；
- **性价比（Value）**--可用服务池内 quality−cost 最大者；
- **最低（Cheapest）**--可用服务池内 cost 最低者。
_Avoid_: 优先级规则（priority rule）、路由规则（routing rule）、评分（scoring）

**缓存优先（CachePreferring）**：
AI 服务与 [角色定义](../CONTEXT.md) 各自声明的 bool 字段，语义为「**不接受缓存丢失**」。请求选中的服务，取 `服务.缓存优先 OR role.缓存优先`：任一为 true 即该组合不接受缓存丢失 → 服务被[独占](#服务独占serviceexclusivity)（从可用服务池移除）；两者皆 false 则容忍缓存被污染 → 服务留在池中仅记映射。服务侧字段随服务注册声明（配置 json），role 侧字段随 [关键词](#关键词routingkeywordroutingkeyword) 一起声明。[最强](#关键词routingkeywordroutingkeyword) 关键词强制缓存优先=false（每次重选与独占稳定持有矛盾）。
_Avoid_: 缓存敏感（cache-sensitive）

**路由令牌（RoutingToken）**：
agent 发起 AI 服务请求时向[AI 服务管理器](#ai-服务管理器aiservicemanager)申请、由 role 持有的内部令牌。role 每次请求无令牌或令牌已删除时申请（按[关键词](#关键词routingkeywordroutingkeyword)选服务），有则复用并传入请求方法；role 切换即删除令牌。令牌与服务 1对1 绑定，构成[令牌映射表](#令牌映射表tokenmappingtable)。
_Avoid_: 会话（session）、连接（connection）

**服务独占（Service Exclusivity）**：
缓存优先组合为 true 时触发的保护动作--被选中的服务从[可用服务池](#可用服务池availableservicepool)移除，由[路由令牌](#路由令牌routingtoken) 1对1 独占，并启用异步计时：自上次请求起 30 分钟无新请求则删除映射、把服务释放回可用服务池。独占期间仅该令牌（及其 role）可用此服务；[最强](#关键词routingkeywordroutingkeyword) 关键词可跨独占边界使用它（此时接管独占，见 [Q13](../grill/ai-service-routing/需求-grill计划.md)）。
_Avoid_: 锁定（lock）、占用（occupation）

**有缓存 / 无缓存（cached / uncached）**：
服务是否已在[令牌映射表](#令牌映射表tokenmappingtable)中注册。有缓存 = 已有令牌→服务映射记录（无论是否独占）；无缓存 = 无映射记录。非最强关键词选服务时优先从无缓存服务中取，仅当可用服务池内所有服务都有缓存时才退而取有缓存服务。注意：有缓存 ≠ 移出可用池（移出由[服务独占](#服务独占serviceexclusivity) 触发）。
_Avoid_: 命中/未命中（hit/miss，旧[缓存命中率](#缓存命中率cachehitrate已废弃) 用语）

**可用服务池（Available Service Pool）**：
[AI 服务管理器](#ai-服务管理器aiservicemanager) 内当前可参与分配的服务集合 = 状态 Available 且未冷却、未被[独占](#服务独占serviceexclusivity)的服务。发生错误冷却的服务移出池并异步计时冷却。关键词（除[最强](#关键词routingkeyword)外）的候选集即此池；最强可跨越池边界看全局服务。

**令牌映射表（Token Mapping Table）**：
[AI 服务管理器](#ai-服务管理器aiservicemanager) 内维护的全局 token→服务 1对1 映射。独占与非独占映射均记录于此。30 分钟无请求释放时删除对应条目。不持久化（进程重启后清空）。
_Avoid_: 服务映射（service mapping，泛指）

**服务评分 lambda（ServiceScoringLambda，已废弃）**：
~~[角色定义](../CONTEXT.md) 上的纯函数，签名 `Func<double, double, double, double>`，基于权重 (Q_w, P_w, C_w) 打分选最高分服务。~~ 已由[关键词](#关键词routingkeyword) 路由替代（2026-08-13，简化模型重构）。
_Avoid_: 优先级规则（priority rule）

**缓存命中率（CacheHitRate，已废弃）**：
~~[AI 服务管理器](#ai-服务管理器aiservicemanager) 为每个可用服务计算的评分（-100~100），基于 last-used 记录与 (roleId, agentId) 比对。~~ 已由「关键词 + [缓存优先](#缓存优先cachepreferring) + [路由令牌](#路由令牌routingtoken) 独占」模型替代（2026-08-13）。
_Avoid_: 缓存命中率（cache hit ratio）

## 硬错误降级

**硬错误降级（Hard Error Fallback）**：
ApiRequestSystem 发送失败时的处理策略。硬错误分三档，决策顺序为"先重试，再降级/终止"：
- **瞬态错误（Transient）**--可重试同服务。如 429 限流（带 Retry-After）、网络抖动超时。`AiService.SendAsync` 按重试策略自动重试。
- **服务级错误（ServiceUnavailable）**--该 AI 服务不可用，降级（manager 标记不可用后删除令牌、重新申请）。如 API key 失效、配额耗尽、模型不存在、服务商 5xx、服务商明确拒绝。
- **全局级错误（GlobalFatal）**--框架级终止。如网络中断、DNS 解析失败、TLS 握手失败。

AI 服务自身封装其特有硬错误的识别（client 翻译异常）与解决建议，但**不决策**。ApiRequestSystem 是唯一决策者，根据错误分类决定重试/降级/终止。

**重试与降级分层**：
- **重试在 `AiService`**：`AiService.SendAsync` 接收 `AiRetryPolicy` 参数，捕获 `Transient` 类型的 `AiServiceException` 按策略自动重试同服务。重试耗尽后抛出 `AiServiceException`（Category 仍为 Transient，标记重试耗尽）。
- **降级/终止在 `ApiRequestSystem`**：收到 `AiServiceException` 后按 Category 决策--Transient 重试耗尽 -> SetCooldown + RemoveToken -> 重新申请令牌；ServiceUnavailable -> SetPermanentlyUnavailable + RemoveToken -> 重新申请令牌；GlobalFatal -> 框架终止。
- `IAiServiceClient` 不持有重试逻辑，只负责发请求 + 翻译异常为 `AiServiceException`（含 `AiErrorCategory`）。
_Avoid_: 重试（retry，此名专指同一服务的瞬态重试，与降级不同）

## 异常与错误分类

**响应截断（Response Truncation）**：
AI 响应因达到 max_tokens 上限而提前终止（`finish_reason="length"`）。按截断位置分两类：**工具调用中途截断**（已累积工具调用，参数不完整，由参数解析层标 Error、LLM 下一轮自行重试）与 **[思考截断](#思考截断thinking-truncation)**（思考阶段被截断，无正文无工具调用，由[续写](#续写continuation)承接）。截断**不是服务故障**——不抛异常阻止数据进入流程（与 ADR 0027"错误结果直接传 agent"一致）。区别于 [流式截断标记](bridges)（UI 显示层概念）。
_Avoid_: 流式截断（在 AMS 中此名专指 UI 显示截断，非本概念）

**思考截断（Thinking Truncation）**：
[响应截断](#响应截断response-truncation) 的无工具调用子情形——流式响应在思考阶段（reasoning_content 输出中）达到 max_tokens 上限，尚未产出正文与工具调用。特征：`finish_reason="length"` 且 `ThinkingContent` 非空、`Content` 与 `ToolCalls` 皆空。语义：不静默丢弃思考，由[续写](#续写continuation)承接；[续写](#续写continuation)不收敛时[降级报错](#降级报错fallback-error)。
_Avoid_: 纯文本截断（旧称，覆盖不了"思考截断"这种连正文都没有的情形）

**续写（Continuation）**：
[思考截断](#思考截断thinking-truncation) 后的自动继续推理机制——截断不是终点，而是触发续写的信号。保留已产生的思考，自动触发新一轮请求继续推理，直到模型产出正文或工具调用。续写期间流程不回 Idle、不把截断当空回复。
_Avoid_: 静默重试（silent retry，指空回复重试，语义不同）

**降级报错（Fallback Error）**：
[续写](#续写continuation) 连续 N 次仍不收敛（仍[思考截断](#思考截断thinking-truncation)）时的兜底语义——不再静默丢弃，降级为可见错误（标 Error / 写错误汇报），流程可见地失败。
_Avoid_: 静默丢弃（silent drop，被本语义取代）

**AI 服务异常（AiServiceException）**：
`IAiServiceClient` 翻译服务商特有异常后抛出的异常类型，携带错误分类供 `AiService`（重试层）和 `ApiRequestSystem`（决策层）处理。字段 `ServiceId` + `AiErrorCategory`（`Transient`/`ServiceUnavailable`/`GlobalFatal`）+ `RetryAfter`（`TimeSpan?`，429 的 Retry-After 头，由 client 从 HTTP 响应头解析填入）+ `IsRetryExhausted`（`bool`，重试耗尽标记）。client 异常翻译映射：HTTP 429 -> Transient（带 RetryAfter）；HTTP 408/网络异常 -> Transient；HTTP 401/403/404/5xx -> ServiceUnavailable；DNS/TLS 失败 -> GlobalFatal；CancellationToken 取消 -> 透传 OperationCanceledException（不翻译）。

**AI 错误分类（AiErrorCategory）**：
枚举，三档：`Transient`（瞬态，可重试同服务：429/408/网络抖动）、`ServiceUnavailable`（服务级，降级：401/403/404/配额耗尽/5xx）、`GlobalFatal`（全局级，框架终止：网络中断/DNS/TLS）。

## 请求路径与响应

**请求路径（Request Path）**：
AI 服务调用的两条路径，由 `AiServiceModule.EnableStreaming` 控制：
- **非流式路径（Non-streaming Path）**：`EnableStreaming=false`（默认）。`ApiRequestSystem` 调用 `AiService.SendAsync` -> `IAiServiceClient.SendAsync`，返回完整 `AiResponse`。承载服务分配、降级、重试等全部发送硬逻辑。
- **流式路径（Streaming Path）**：`EnableStreaming=true`。`ApiRequestSystem` 调用 `AiService.SendStreamAsync` -> `IAiServiceClient.SendStreamAsync`，逐步产出 `AiStreamChunk`。chunk 旁路投递给桥接层（`StreamStartedEvent` 携带 `ChannelReader<AiStreamChunk>`），同时 Done chunk 携带完整 `AiResponse` 返回核心流程。核心流程和解析器在两条路径中均使用完整 `AiResponse`，流式是"展示旁路"。
_Avoid_: 流式模式（streaming mode，此名专指单次请求的传输方式，非架构级路径区分）

**AI 流式 chunk（AiStreamChunk）**：
流式传输的最小单位，sealed 类 + 枚举 `AiStreamChunkType`（`Thinking`/`Content`/`Done`/`Reset`）。Thinking/Content 携带 `Delta`（增量文本），Done 携带 `FinalResponse`（完整 `AiResponse`）+ `Usage`，Reset 用于流中重试前指示消费端清空已显示内容。四个静态工厂方法：`Thinking(delta)`/`Content(delta)`/`Done(response)`/`Reset()`。

**AI 响应（AiResponse）**：
`IAiServiceClient.SendAsync` 的返回值，纯响应数据，不耦合 `Message` 的生命周期约束（Id/Owner/Tags 是 AMS 内部概念，不泄漏到 client 接口）。字段：`UsedServiceId`（实际使用的服务ID，client 返回时为 null，由 `AiService.SendAsync` 在 client 返回后覆盖设置为 `this.ServiceId`）+ `Content`（助手正文文本，可空）+ `ThinkingContent`（思考内容，独立于正文，不参与解析，可空。DeepSeek thinking 模式下 tool call 轮次必须通过 `Message.ReasoningContent` 传回 API，非 tool call 轮次不需要传回）+ `ToolCalls`（`IReadOnlyList<MessageToolCall>?`，工具调用列表）+ `Usage`（`AiUsage?`，Token用量）。`ReplyParseSystem` 负责从 `AiResponse` 提取数据 -> 构造 `AssistantRecord` + `ToolCallRecord` -> 转 `Message` 追加到 `ParseResultEntry`。

**AiUsage**：
Token 用量数据（sealed 纯数据值）。字段 `InputTokens` + `OutputTokens` + `ThinkingTokens`（`int?`）。
_Avoid_: 用量统计（usage statistics，此名专指聚合统计而非单次请求用量）

## 模态接口

**模态接口（Modality Interface）**：
定义在 `IAiServiceClient` 实现类上**额外实现**的独立接口，声明该 client 支持的模态能力（如视觉、听觉）。模态接口方法接收可变消息列表（`List<Message>`）和 [拓展模态条目](../Context/CONTEXT.md) 列表，**原地编辑**消息列表--通过 GUID 匹配找到 [占位 message](../Context/CONTEXT.md) 并替换为符合服务商协议的 message（如 OpenAI: content 数组含 `image_url` data URI base64 + text prompt）。模态接口由 [AI 服务](#ai-服务aiservice) 在 `SendAsync`/`SendStreamAsync` 调用前通过 `ApplyModalityContent` 方法驱动，而非与 `IAiServiceClient.SendAsync` 平行--模态数据经 [模态注册表](#模态注册表modalityregistry) 随 `AiRequest` 传递，占位 message 进入对话历史。当前预置两个模态接口：`IVisionCapable`（视觉，`ApplyVisionContent`）、`IAudioCapable`（听觉，`ApplyAudioContent`）。
_Avoid_: 多模态服务（multimodal service，此名泛指，AMS 中专指模态接口）、能力接口（capability interface，泛指）

**模态能力（Modality Capability）**：
一个 AI 服务 client 通过实现模态接口而具备的具体模态处理能力。服务选择时，[角色定义](../CONTEXT.md) 的 `RequiredModalities` 声明所需模态接口集合，`AiServiceManager` 过滤掉 client 未实现所需模态接口的服务。模态能力是服务过滤的依据，不是[关键词](#关键词routingkeywordroutingkeyword)维度--不满足模态要求的服务直接排除，不参与关键词路由。

**模态能力集合（Modality Capabilities）**：
[AI 服务](#ai-服务aiservice) 上的公开只读属性（`IReadOnlySet<Type>`），在构造时扫描 client 实现的模态接口类型并缓存。`AiServiceManager.AcquireToken` 遍历候选服务时检查此属性是否包含所需模态接口类型，避免每次请求重复反射检查。

**模态注册表（Modality Registry）**：
[上下文转接器](../Context/CONTEXT.md)（ContextAdapter）在协议折叠时为每种输入模态维护的数据结构，持有该模态的 [拓展模态条目](../Context/CONTEXT.md) 引用列表。注册表随 `AiRequest` 传递给 AI 服务 client，client 根据注册表和自身实现的 [模态接口](#模态接口modalityinterface) 方法对主请求体进行最后编辑（移除占位 message，填充符合服务商协议的 message）。注册表直接引用拓展模态容器条目，不拷贝数据。
