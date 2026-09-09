# 反射式工具方法注入 ToolCallContext

## 状态

已接受（2026-07-03）

## 背景

`ToolFunctionFromMethod` 的参数绑定器（`BuildArgumentBinder`）原本只把 `CancellationToken` 作为特殊类型注入，反射式 `[ToolFunction]` 方法无法获得 `ToolCallContext`。只有 CSDelegate 方式（`ToolFunctionFromDelegate`）能通过闭包拿到 context。

这意味着需要访问 Agent 数据（如 `ConfigModule.WorkspaceRoot`、动态模块注册）的工具只能用 CSDelegate 实现，无法用 `[ToolFunction]` 静态方法——与 `TOOL-DEVELOPMENT-GUIDE` 5.3「反射工具通过 `context.Agent` 访问模块数据」的示例矛盾。BasicTools 移植（12 个工具均需访问 context）使该缺口成为阻塞。

## 决策

扩展 `ToolFunctionFromMethod`，把 `ToolCallContext` 作为第二个特殊参数类型，与 `CancellationToken` 完全对称处理：

- `ExtractParameters` 跳过 `ToolCallContext`（不进入 JSON Schema）
- `BuildArgumentBinder` 命中 `ToolCallContext` 类型时注入执行时的 context 实例

工具方法声明 `ToolCallContext context` 参数即可获得执行上下文，框架自动注入。

## 考虑的替代方案

- **BasicTools 改用 CSDelegate**：被否决——放弃计划决策「静态类 + `[ToolFunction]`」，失去反射自动 schema 推导。
- **BasicTools 改为实例类持有 Agent 引用**：被否决——违反「工具无状态，从 `ToolCallContext` 获取」，且与扫描器实例化规则冲突。

## 后果

- 反射式工具与 CSDelegate 工具获得同等的 context 访问能力
- `TOOL-DEVELOPMENT-GUIDE` 5.3 示例对反射工具生效
- `ToolCallContext` 参数不进入 LLM 可见的 tools schema（与 `CancellationToken` 一致）
