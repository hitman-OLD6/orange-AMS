# 0015 - AI 服务机制与 ConversationModule 提升为核心模块

## 状态
已接受

## 上下文

ADR 0013 决定 AMS 独立项目不依赖 SK，ADR 0014 完成工具调用自建体系。但 AI 服务机制（替代 SK `IChatCompletionService` 的完整链路）尚未实现，骨架代码中 `AiServiceModule` 仅是 8 行空壳类。

AI 服务机制 grill（2026-07-01 ~ 07-02）对齐了完整设计，涉及 40 项决策。同时发现 `ConversationModule` 需从普通模块提升为核心模块——因为 `ReplyParseSystem` 附着其上且由 agent 核心流程链路直接调用，agent 需直接引用。

## 决策

### 1. ConversationModule 提升为核心模块

- `ConversationModule` 从普通模块提升为核心模块，默认加入 `AgentOptions`（agent 直接引用）
- `AgentOptions` 从 7 参数升为 8 参数（核心5：Config/Role/ContextManager/AgentFlow/Conversation + 框架3：AiService/ToolRegistry/RoleRegistry）
- `ConversationModule` 实现 `IContextContributor`，构建方法遍历 `List<ContainerEntry>` 注入到操作容器
- `ReplyParseSystem` 附着在 `ConversationModule` 上，由 agent 核心流程机制（流程链路）调用

### 2. Message 改造为可直接转为 API 请求

- `Message` 增加 `ToolCalls`（`IReadOnlyList<MessageToolCall>?`，仅 Author=Assistant 时有值）+ `ToolCallId`（`string?`，仅 Author=Tool 时有值）
- 新增 `MessageToolCall`（sealed 纯数据值，放 `Orange.Ams` 根命名空间）：`Id` + `FunctionName` + `ArgumentsJson`
- 工具调用信息以强类型字段承载，不序列化为 JSON 塞入 Fragment
- `ToolCallRecord.ToMessage()` 设置 `ToolCalls` 字段，`ToolResultRecord.ToMessage()` 设置 `ToolCallId` 字段

### 3. AI 服务三层架构

- **`IAiServiceClient`**（纯协议层接口）：`ProviderName` 属性 + `Initialize(JsonElement config, string apiKey)` 方法 + `SendAsync(AiRequest, CancellationToken) → AiResponse` 方法。每个服务商一个实现类，无参构造函数 + Initialize 两步式创建。不持有重试逻辑。
- **`AiService`**（框架级基础设施对象）：持有 `IAiServiceClient` 实例 + quality/cost 参数 + 重试逻辑。`SendAsync(AiRequest, AiRetryPolicy, CancellationToken)`——retryPolicy 每次请求传入（AiService 是框架级共享对象，不绑定 agent 级配置）。
- **`AiServiceManager`**（框架级注册表）：构造时扫描 `[AiServiceProvider]` 特性建立 provider→client 类型映射。`LoadFromDirectory(workspaceRoot)` 显式加载 json。维护服务状态（Available/CoolingDown/PermanentlyUnavailable）。

### 4. 请求/响应数据模型

- **`AiRequest`**：`Messages`（`IReadOnlyList<Message>`）+ `Tools`（`IReadOnlyList<ToolFunction>?`，client 负责序列化）+ `Options`（`AiRequestOptions`）
- **`AiResponse`**：`UsedServiceId`（client 返回 null，AiService 覆盖设置）+ `Content` + `ThinkingContent` + `ToolCalls`（`IReadOnlyList<MessageToolCall>?`）+ `Usage`（`AiUsage?`）。纯响应数据，不耦合 Message 生命周期。
- **`AiRequestOptions`**：`Temperature`/`MaxTokens`/`TopP`，默认 0.7/4096/null
- **`AiRequestContext`**：`HasToolCalls` + `MessageCount`（骨架阶段从 AiRequest 推导）
- **`AiServiceInfo`**：`ServiceId` + `Provider` + `Quality` + `Cost`

### 5. 双路径设计

- **非流式路径**：框架内部流程唯一路径，`ApiRequestSystem` 调用 `IAiServiceClient.SendAsync` 返回完整 `AiResponse`
- **流式路径**：面向 UI，骨架阶段接口预留，实现后置

### 6. 硬错误三档分类与分层处理

- **`AiErrorCategory`** 枚举：Transient（429/408/网络抖动）/ ServiceUnavailable（401/403/404/5xx）/ GlobalFatal（DNS/TLS）
- **重试在 `AiService`**：捕获 Transient 按 `AiRetryPolicy` 重试（单一 MaxRetries=3，429 优先 Retry-After 头），耗尽后抛 `AiServiceException(IsRetryExhausted=true)`
- **降级/终止在 `ApiRequestSystem`**：Transient 重试耗尽 → SetCooldown → 降级；ServiceUnavailable → SetPermanentlyUnavailable → 降级；GlobalFatal → 框架终止
- client 翻译异常为 `AiServiceException`（含 Category + RetryAfter），不决策

### 7. 优先级规则

- 签名 `Func<AiRequestContext, AiServiceInfo, double>`，负值禁用服务
- 默认规则：纯 `Quality`
- `ApiRequestSystem` 每次请求实时计算，降级时基于原始列表跳过已失败服务

### 8. json 两阶段反序列化

- **通用字段**（manager 解析）：serviceId/provider/quality/cost/apiKey
- **服务商特有字段**（client 解析）：manager 把 `JsonElement` + apiKey 交给 client 的 `Initialize`
- `[AiServiceProvider("deepseek")]` 特性标注建立 provider→client 映射，反射读特性不创建实例

### 9. if_wait/layer 协议参数注入

- `ToolRegistrySystem.GetVisibleTools()` 时通过 `ToolFunction.WithParameters(ToolParameter[])` 创建附加 if_wait/layer 参数的副本
- `WithParameters` 是 `ToolFunction` 抽象方法，子类实现拷贝逻辑，副本重新调用 `ToolSchemaBuilder.BuildFunctionSchema`
- `ReplyParseSystem` 解析时从 `ArgumentsJson` 提取 if_wait/layer，设置到 `ToolCallHandle.IfWait`/`ToolCallHandle.Layer`
- client 直接使用 `ToolFunction.FunctionSchema` 作为 API tools JSON

### 10. ContextAdapter 职责

- 从 `ContextContainer` 提取 `IReadOnlyList<Message>` + 从 `ToolRegistrySystem` 拉取可见工具 + 从 `AiServiceModule` 取 `RequestOptions` → 组装 `AiRequest`
- 是 `ContextContainer` 到 `AiRequest` 的唯一转换器

### 11. DeepSeek client 实现

- `DeepSeekChatClient` 实现 `IAiServiceClient`，标注 `[AiServiceProvider("deepseek")]`
- `Initialize` 读取 endpoint/model/enableThinking/reasoningEffort
- `SendAsync` 把 `AiRequest` 转为 DeepSeek API 请求（OpenAI 兼容格式），Fragment 按序拼接为 content
- 异常翻译：429→Transient(带RetryAfter)/408/网络→Transient/401/403/404/5xx→ServiceUnavailable/DNS/TLS→GlobalFatal
- 响应解析：content→Content/reasoning_content→ThinkingContent/tool_calls→ToolCalls/usage→AiUsage

## 理由

### 为何 ConversationModule 提升为核心模块

- `ReplyParseSystem` 附着其上且由 agent 核心流程链路直接调用
- agent 需直接引用 `ConversationModule`，通过 `GetModule<T>()` 查询不符合高频访问需求
- `ConversationModule` 是对话历史数据载体，是 agent 身份的一部分（"agent 知道什么对话"）

### 为何 Message 改造而非引入 AiChatMessage

- 用户明确要求 Message 可直接转为 API 请求
- 避免引入额外转换类型（AiChatMessage），减少类型数量
- 工具调用信息是消息本身的内容（像 Fragment 一样），不是需要移到 owner 的元数据

### 为何重试在 AiService 而非 ApiRequestSystem

- AiService 持有 IAiServiceClient，天然是重试执行点
- ApiRequestSystem 关注"选哪个服务+降级"，不应陷入单服务内部重试细节
- 旧代码重试在 AiService，迁移成本低

### 为何 json 两阶段反序列化而非 providerOptions 自由字典

- 通用字段强类型解析（manager 负责），服务商特有字段由 client 自行解析
- 避免强类型 schema 不断扩展，避免自由字典失去类型安全
- client 是服务商适配层，本就该负责解析自己的配置

## 后果

### 正面
- AI 服务机制完整自建，AMS 完全不依赖 SK 的 AI 调用能力
- 三层架构（client→AiService→AiServiceManager）关注点分离清晰
- Message 可直接转为 API 请求，无需中间转换类型
- DeepSeek client 可端到端测试

### 负面
- `AgentOptions` 从 7 参数升为 8 参数，需更新 Agent/AgentBuilder/TestAgentFactory 等
- `Message` 改造影响 `ToolCallRecord`/`ToolResultRecord` 的 `ToMessage()` 实现
- `ToolFunction` 需增加抽象 `WithParameters` 方法，子类需实现
- DeepSeek client 涉及 HTTP 请求构造，骨架阶段工作量较大

### 对 ADR 0014 的影响

ADR 0014 的"7 参数 AgentOptions"被本 ADR 修订为 8 参数（ConversationModule 提升）。`Agent` 构造函数从拆解 7 个模块改为 8 个。

### 对 ADR 0012 的影响

ADR 0012 的"8 个核心/框架模块"恢复为 8 个（KernelModule 废弃降为 7，ConversationModule 提升升回 8），但成员不同：移除 Kernel，加入 Conversation。
