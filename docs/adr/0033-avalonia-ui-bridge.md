# ADR 0033: Avalonia UI 桥接层骨架

**日期**: 2026-07-16

**状态**: 已接受（骨架完成，后续阶段待实现）

**影响范围**: 架构级（内核、app 层、新建 UI 项目）

## 背景

AMS 框架现有交互入口仅为 Playground（Console 宿主）。需要图形化 UI 宿主，支持：
- 桌面窗口化交互（代替纯 Console）
- 多 agent 委托树可视化导航
- 对话记录的模块/条目层级查看与编辑
- agent 内部模块数据的监视与外部修改

选型：Avalonia 12.1.0（跨平台 .NET UI 框架），Fluent 主题，桌面经典形态。

## 决策

### 1. 项目组织

新建单一可执行项目 `Orange.Ams.UI`，目录 `Ams/ui/`（与 `app/`、`playground/` 平级）：

| 项 | 值 |
|----|-----|
| OutputType | Exe |
| TargetFramework | net10.0 |
| 项目引用 | `Orange.Ams.App`（传递依赖内核 `Orange.Ams`） |
| 包引用 | `Avalonia.Desktop 12.1.0`、`Avalonia.Skia 12.1.0`、`Avalonia.Themes.Fluent 12.1.0`、`Avalonia.Fonts.Inter 12.1.0` |
| 不与 Playground | 互不引用 |

内核 csproj 加 `InternalsVisibleTo("Orange.Ams.UI")`（UI 桥接 System 需访问 `AgentFlowModule.EventBlock`/`FlowSystem` 等 internal 成员）。

### 2. 桥接公开 API 上提到内核（Q6 决策）

**矛盾**：桥接公开 API（Start / SubmitAndWaitAsync / WaitForCompletionAsync / RunAsync）仅定义在 app 层 sealed `BridgeModule` 上，内核 `BridgeModuleBase` 为无成员标记类。`OrangeApp.Bridge` 属性类型是 `BridgeModule?`，工厂注入 `BridgeModuleBase` 派生类时编译失败；Playground 经 `app.Bridge!.Start` 等多态调用依赖这些方法。

**决策**：四个方法新增为 `BridgeModuleBase` 的 abstract 成员：

```csharp
public abstract void Start(CancellationToken ct);
public abstract Task SubmitAndWaitAsync(string input, CancellationToken ct);
public abstract Task WaitForCompletionAsync(CancellationToken ct);
public abstract Task RunAsync(CancellationToken ct);
```

- `BridgeModule`（app 层）改为 `override`（方法体不变）
- `OrangeApp.Bridge` 类型改为 `BridgeModuleBase?`
- `ReplaceBridge` 去掉 `is BridgeModule` 类型检查
- Playground 零改动（多态）
- `AvaloniaBridgeModule` 同样 override

### 3. 桥接三件套架构

UI 项目新写 Avalonia 版完整桥接三件套（不继承 app 层 sealed 实现）：

| 组件 | 基类 | 职责 |
|------|------|------|
| `AvaloniaBridgeModule` | `BridgeModuleBase`（内核） | 桥接模块身份 + override 四公开 API |
| `AvaloniaBridgeSystem` | `SystemBase`（内核） | 事件循环（ActionBlock 串行）+ 多 agent BroadcastBlock 动态 LinkTo + Dispatcher.Post 跨线程投递 |
| ~~`AvaloniaRenderer`~~ | — | **不实现**——Q4 决策 C：System 直驱 ViewModel，不使用 IOutputRenderer（被 ADR 0034 修订：System 经 UiSignal 投递 ViewModel，不直驱） |

数据流：`RunFlowSystem → BroadcastBlock → LinkTo → AvaloniaBridgeSystem.ActionBlock → Dispatcher.Post → ViewModel 状态更新 → Avalonia 数据绑定渲染`

### 4. 多 agent 事件聚合

内核 `AgentRegistry` 新增生命周期事件（内核只触发，回调由宿主订阅）：

| 事件 | 触发时机 |
|------|----------|
| `AgentRegistered : event Action<Agent>` | `Register` 成功后 |
| `AgentUnregistered : event Action<Guid>` | `Unregister` 成功后 |

`AvaloniaBridgeSystem.SetupLink`：
1. 为主 agent 的 `EventBlock` 建立 `LinkTo`
2. 订阅 `AgentRegistry.AgentRegistered` / `AgentUnregistered` 事件
3. agent 出现时动态 `LinkTo` 其 `EventBlock`，销毁时 `Dispose` 链接
4. 事件经 `record AgentEvent(Guid AgentId, FlowEvent Event)` 包装携带 agentId
5. ViewModel 按 `agentId` 路由到当前选中 agent 的会话

### 5. 外部修改接口（内核新机制）

新增独立于 `IArchiveSerializable` 的编辑接口（writer/reader 模式，"应用新数据"语义非"重建"）：

| 类型 | 位置 | 职责 |
|------|------|------|
| `IExternallyEditable` | `Ams/src/Editing/` | 模块按需继承：`WriteSnapshot()` → `EditSnapshotWriter`、`ApplySnapshot(reader)` |
| `EditSnapshotWriter` | `Ams/src/Editing/` | 泛型 `Write<T>` 按类型分发（基本类型 / IExternallyEditable 递归 / 集合递归 / JsonObject），`WriteType` 写 `__type` |
| `EditSnapshotReader` | `Ams/src/Editing/` | 泛型 `Read<T>` 对称读取，`ReadType` / `GetTopLevelKeys` / `GetJsonValue` 供通用策略遍历 |

与 `ArchiveWriter`/`ArchiveReader`（sealed, internal 构造）完全分离，不复用。

### 6. 编辑策略注册表框架

桥接层维护类型名 → 编辑 UI 策略注册表：

| 组件 | 职责 |
|------|------|
| `IEditStrategy` | 接口：`CreateEditPanel(snapshot, applyCallback) → Control` |
| `EditStrategyRegistry` | 注册表：命中返回定制策略，未命中返回 `GenericEditStrategy` |
| `GenericEditStrategy` | 通用策略（骨架）：遍历顶层键生成只读 TextBlock，"应用"按钮禁用 |

**骨架阶段**：注册表空（无定制策略），所有类型走通用策略。

### 7. 三栏 UI 信息架构

借鉴 Unity 引擎风格：

| 栏位 | 宽度 | 绑定 VM | 骨架内容 |
|------|------|--------|----------|
| 左栏 | 260px | `AgentTreeViewModel` | TreeView 展示 agent 委托树（骨架仅主 agent 根节点） |
| 中栏 | `*` | `ConversationListViewModel` | ItemsControl 对话记录列表 + 底部 TextBox + 发送按钮 |
| 右栏 | 320px | `InspectorViewModel` | 空态占位 `"选中条目后显示详情"` |

中间用 `GridSplitter` 可调整宽度。

### 8. 入口与生命周期

启动顺序：`AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()` → `OrangeApp.Initialize()` → `CreateMainAgent(bridgeFactory: Avalonia 桥接工厂)` → `MainWindow` 显示 → `viewModel.Initialize(app)` 启动桥接。

退出：`MainWindow` 关闭 → `_cts.Cancel()` → `app.Shutdown()` → Avalonia `Shutdown()`。

### 9. Unicode 转码工具

app 层新增 `UnicodeDecoder.Decode(string?)`，用 `GeneratedRegex` 将 `\uXXXX` 转义序列替换为实际 Unicode 字符。UI 层 `ConversationListViewModel.OnReplyReady` 在赋值 `ToolArgs`/`ToolResultJson` 前调用，避免工具调用记录显示不可读的 `\u` 编码。

## 后果

### 已完成（骨架）

| 阶段 | 内容 | 文件数 |
|------|------|--------|
| S0 | `BridgeModuleBase` 新增 4 个 abstract 方法 | 改 1 + 改 1 |
| S1 | `AgentRegistry` 新增 AgentRegistered / AgentUnregistered 事件 + `Clear` 触发 | 改 1 |
| S2 | `IExternallyEditable` 接口 + `EditSnapshotWriter`/`EditSnapshotReader`（泛型递归） | 新 3 |
| S3 | `OrangeApp.CreateMainAgent` / `LoadMainAgent` 加 `bridgeFactory` 参数，`Bridge` 类型升 `BridgeModuleBase?`，Playground 适配 | 改 2 + 改 1 |
| S4 | UI 项目脚手架（csproj + Program.cs + App.axaml + App.axaml.cs） | 新 4 |
| S5 | 桥接三件套（`AvaloniaBridgeModule` + `AvaloniaBridgeSystem`） | 新 2 |
| S6 | 三栏 ViewModels + MainWindow axaml/cs | 新 3 |
| S7 | 编辑策略框架（`IEditStrategy` + `EditStrategyRegistry` + `GenericEditStrategy`） | 新 1 |
| S8 | 启动集成（`App.axaml.cs` OnFrameworkInitializationCompleted） | 改 1 |

**编译验证**：全项目 0 错误，Playground 回归通过（4 警告均为既有）。

### 实现断点（待后续阶段）

| # | 断点 | 说明 | 依赖 |
|---|------|------|------|
| **BP1** | **多 agent 委托树子节点实时展示** | 左栏 TreeView 骨架仅显示主 agent 根节点。子 agent 节点从 `SubAgentBackendModule.ChildAgentId` 推导父子关系后动态插入/移除 | `AgentRegistry` 事件（已有） |
| **BP2** | **编辑 UI 实际修改能力** | `GenericEditStrategy` 当前只读展示，无"应用"按钮，无法写回。需：表单控件（按 JsonNode 类型生成 TextBox/CheckBox/ComboBox）+ 应用按钮调用 `applyCallback`（触发 `IExternallyEditable.ApplySnapshot`） | `EditSnapshotReader`（已有） |
| **BP3** | **编辑并发安全** | R7 需求：编辑期间暂停 agent 流程。当前未实现暂停/恢复 | `AgentFlowModule` 流程控制 |
| **BP4** | **定制编辑策略** | 为复合容器模块（如 `ConversationModule`）注册定制 `IEditStrategy`，陈列条目+消息层级 | `EditStrategyRegistry`（已有） |
| **BP5** | **归档列表 UI** | 左栏底部折叠区列存档列表，支持新建/读档主 agent（R8 需求） | `IArchiveStore`（已有） |
| **BP6** | **流式增量渲染** | 当前简化：流式完成后整体追加 ChatItem（与 Console 行为对齐）。需：`OnStreamChunk` 增量更新最后一条 ChatItem 的 Text，`OnStreamStart` 初始化占位项 | `AiStreamChunk` 流式事件（已有） |
| **BP7** | **agent 切换时从 ConversationModule 加载历史** | 当前：切换 agent 时清空 Items，仅展示实时流。需拉取 `ConversationModule.Entries` 重建历史列表 | `ConversationModule`（已有） |
| **BP8** | **内核单元测试** | 需求文档验收清单：`AgentRegistered`/`AgentUnregistered` 事件正确性测试，`EditSnapshotWriter`/`Reader` 往返一致性测试（基本类型/嵌套/集合） | 测试项目 `Orange.Ams.Tests` |
| **BP9** | **视觉精修** | Fluent 主题基础上：工具调用卡片视觉（折叠/展开、成功/错误色标）、思考块暗色显示、流式光标动画、字体/间距优化 | — |
| **BP10** | **编辑策略注册表挂载与序列化** | `EditStrategyRegistry` 在 `App` 初始化时注册定制策略。策略本身可能需持久化配置 | `IExternallyEditable.__type`（已有） |

## 相关文档

- 需求文档：[grill/avalonia-ui-bridge/需求.md](../../grill/avalonia-ui-bridge/需求.md)
- 实现计划：[grill/avalonia-ui-bridge/实现.md](../../grill/avalonia-ui-bridge/实现.md)
- 桥接模块 CONTEXT：[src/Bridges/CONTEXT.md](../src/Bridges/CONTEXT.md)
- 旧 GUI CONTEXT：[docs/context/gui/CONTEXT.md](../../docs/context/gui/CONTEXT.md)（旧 OrangeAgent 项目，仅参考）
