# ADR 0039: 工具 Schema 后置模式

## 状态

**已废弃（superseded by ADR 0041 动态工具静态化）**

> 2026-08-09 裁决：wrapper 方案效果很差（注意力提升有限、缓存率低、LLM 从文本 catalog 提取 schema 正确率下降），
> 由"动态工具静态化"取代：tools 数组直接传真实 schema，工具表缓存于 `ToolRegistrySystem`，
> 只允许 Role 切换 / MCP/provider 变更 / 工具没收等低频事件改变工具表。
> 相关代码已 `#if false` 封存（`WrapperToolFunction`、`IToolCatalogProvider`、`ContextAdapter`/`ReplyParseSystem` 的 `UseToolCatalog` 分支、`ConfigModule.UseToolCatalog`）。

## 背景

当前 AMS 框架在构建 AI 请求时，将所有可见工具的完整 schema 放入 API 请求的 `tools` 数组（OpenAI function calling 格式）。`tools` 数组是 API 请求的顶层字段，不在 messages 中。

问题：框架的工具列表非常容易变化（FileWindow 打开/关闭、DelegationBackend 创建/销毁、模态工具加载/卸载等）。每次 tool 可见性变化都会改变 `tools` 数组，导致整个请求的缓存键变化，从第一条 message 开始全部 cache miss。缓存命中率下降到约 75%，延迟和成本大幅增加。

缓存命中率（CacheHitRate）机制已在 `AiService/CONTEXT.md` 中定义，基于 roleId+agentId 的缓存评分。但即使 roleId+agentId 完全匹配，tools 数组变化仍会导致 provider 侧缓存 miss。

## 决策

引入**工具 Schema 后置模式**（Tool Schema Post-Position Mode），通过配置开关控制（`ConfigModule.UseToolCatalog`，默认 false）：

1. **API 请求的 `tools` 数组**只放一个包装工具（Wrapper Tool，名为 `call_tool`），参数为 `{toolid: string, arguments: object}`。`tools` 数组永远不变，顶层缓存键稳定。

2. **真实工具的 schema** 以"工具目录"（Tool Catalog）消息形式，作为 user 角色消息追加在对话历史之后（messages 末尾）。tool 可见性变化时只影响尾部 catalog 消息，conversation 前缀缓存完全保护。

3. **响应解析**：`ReplyParseSystem` 在后置模式下从 wrapper 的 arguments 中解包 `{toolid, arguments}`，提取真实工具名和参数，路由到真实工具执行。下游所有组件（ToolExecutionSystem、历史参数截断、压缩投影、归档恢复）看到的都是真实工具名和真实参数，完全透明。

4. **非破坏性**：保留旧路径，默认不启用。tool 变化少的 agent 可继续走旧路径。

## 权衡

### 优势
- **缓存命中率提升**：tool 可见性变化不再击穿 conversation 前缀缓存
- **非破坏性**：配置开关控制，旧路径完全不变
- **下游透明**：解包在解析阶段完成，下游零改动

### 风险
- **LLM 能力依赖**：LLM 需从文本 catalog 中读取 schema 并构造参数，而非从原生 tools 数组中获取。这是 LLM 能力问题，非协议兼容性问题。若正确率大幅下降则回退。
- **Token 消耗**：catalog 消息增加请求 token 量。但缓存命中时 catalog 在 prefix 中不重复计费；缓存未命中时多出的 token 相对整体请求占比小。

### 为何不放入 section 系统
工具目录不是对话数据，不需要 section 定位和操作容器抽象。直接在 ContextAdapter 层追加消息更简单直接，且不污染 IContextContributor 管线。

## 术语

新增术语定义在 `Tools/CONTEXT.md`：
- 工具 Schema 后置模式（Tool Schema Post-Position Mode）
- 包装工具（Wrapper Tool）
- 工具目录（Tool Catalog）

## 参考

- 需求文档：`grill/tool-cache-optimization/需求.md`
- 实现文档：`grill/tool-cache-optimization/实现.md`
- 缓存命中率术语：`AiService/CONTEXT.md`
- grill 模式的 bool 控制参考：`TaskConfigModule.EnableGrillMode`
