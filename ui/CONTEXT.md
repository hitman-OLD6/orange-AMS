# UI 术语表

AMS Avalonia 桌面 UI（`Ams/ui`）的术语定义。涵盖三栏信息架构下的展示形态与视觉体系术语。

## 混合日志流（Mixed Log Stream）

**混合日志流（Mixed Log Stream）**：
中栏对话展示形态。对话条目（用户输入、助手回复）与系统条目（工具调用、上下文更新、历史压缩、错误等）按时间序混排于同一滚动列表，不按角色分栏、不用聊天气泡。为 ADR 0033 决策 7（三栏信息架构）下 S6 骨架的实现形态，代码见 `ConversationListViewModel` 与 `MainWindowViewModel.ChatItems`。UI 视觉改动必须保持该形态，不得改为气泡式或按角色分栏。
_Avoid_: 气泡式对话（bubble chat，非本项目形态）、消息列表（message list，泛义）

## 剪贴板持久化（Clipboard Persistence）

**剪贴板持久化（Clipboard Persistence）**：
使 OLE 延迟渲染的剪贴板数据在源进程退出后仍可用的操作。Avalonia Win32 剪贴板 `SetDataAsync` 仅 `OleSetClipboard`（系统只持数据对象指针，数据存源进程内存），源进程退出未 flush 则内容丢失。经 `OleFlushClipboard()`（关闭路径 P/Invoke，同步）或 `IClipboard.FlushAsync()`（复制按钮路径，框架标准）实现。
_Avoid_: 剪贴板缓存、剪贴板备份

## 滚动记录（Scroll Record）

**滚动记录（Scroll Record）**：
对话列表中每个 agent 节点独立维护的会话滚动状态，由「距底距离」与「黏底标记」二元组组成。切换 agent 时保存当前会话记录并恢复目标会话记录，保证往返切换后视口相对内容底部的位置不变。
_Avoid_: 滚动条全局共享（旧行为，仅单一 Offset）

**距底距离（Offset From Bottom）**：
视口底部距对话内容底部的像素距离，0 = 视口在底部。恢复滚动位置时按"底部锚定"：先滚到底再上移该距离。方向与 `ScrollViewer.Offset`（从上往下，0 = 顶部）相反。
_Avoid_: 滚动偏移（Offset，方向相反易混）

**黏底（Stick To Bottom）**：
内容增长时自动滚动到底部跟随的显示状态。判定语义：用户滚到底部启用，明显上滚（超出宽限）取消；切走再回来时黏底标记随滚动记录恢复。
_Avoid_: 跟随模式（FollowMode，agent 树跟随，无关）

**黏底宽限（Sticky Tolerance）**：
判定"是否在底部"的像素容差。距底距离小于宽限即视为在底部，维持黏底。思考区因流式增长快，宽限显著大于普通对话列表。
_Avoid_: 精确到底（2px 容差，流式下难启动黏底）

## 整条文本选择（Whole-Text Selection）

**整条文本选择（Whole-Text Selection）**：
对话条目内 markdown 渲染产物以**单个** `SelectableTextBlock` 承载全部文本（样式走 Inlines/Run），因此原生支持跨行/跨段/整条连续框选复制。Avalonia 的跨段连续选择只有"单控件承载全部文本"这一原生可靠路径（多控件渲染+外部模拟选择会与原生指针捕获冲突，已被否决，见 `grill/markdown-render` IQ7）。实现见 `MarkdownRenderer`。
_Avoid_: 跨块选择（多控件方案，已废弃）

## 单选选中（Selection）

**单选选中（Selection）**：
UI 中当前聚焦对象的全局唯一选择状态——要么是 agent 树中的一个节点（活跃/归档），要么是混合日志流中的一条对话条目，二者互斥。点击一方自动取消另一方；Inspector 显示最后被选中的对象。agent 树侧状态在 `AgentTreeViewModel.SelectedNode`（含节点 `IsSelected` 视觉高亮）；对话条目侧在 `MainWindowViewModel.SelectChatItem`。视觉高亮清除与对话上下文（`CurrentAgentId`）解耦——清选中不等同于清上下文。
_Avoid_: 多选、选中集合、选中状态与当前会话混为一谈

## AT 中心布局（AT-Centric Layout）

**AT 栏（AT Panel）**：
左栏双态之一：列出当前工作区全部 [AT](../src/Handles/CONTEXT.md)，上区为[激活 AT](#激活-at-active-at)、下区为[归档 AT](#归档-at-archived-at)；与 agent 树互斥切换（点击活跃 AT 展开 agent 树，返回键切回）。归档 AT 点击 = 查看（归档查看器只读），侧边按钮 = 激活/删除，右键菜单提供"销毁并归档"（活跃 AT）。
_Avoid_: 任务列表（泛义）、主 agent 列表（旧 Home 视图形态，已废弃）

**激活 AT（Active AT）**：
运行时实例存在的 [AT](../src/Handles/CONTEXT.md)（主 agent 及其派生对象在内存中），显示于 AT 栏上区；后台独立运行，不依赖 UI 选中状态；返回键切走仅是视图切换。
_Avoid_: 运行中任务（口语化）、活跃任务

**归档 AT（Archived AT）**：
运行时无实例、仅存在磁盘归档（`.ams/archives/`，at-snapshot.json / index.json）的 [AT](../src/Handles/CONTEXT.md)，显示于 AT 栏下区；激活后经读档重建转为激活 AT 并自动选中。
_Avoid_: 存档任务、历史任务

**新建任务面板（New Task Panel）**：
未选中任何 AT 时中栏与右栏合并而成的面板：初始为"新建任务"按钮，点击后原地切换为入口 Role 列表 + 返回键（[入口 Role](../src/Assets/CONTEXT.md) 选定即创建主 agent + AT 并自动选中）。旧全屏 Home/NewAgentMenu 视图废弃。
_Avoid_: 菜单视图（旧 NewAgentMenu 形态）、主页（旧 Home 形态）

**per-AT 记忆（Per-AT Memory）**：
每个 AT 独立记住自己上次选中的 agent（含[滚动记录](#滚动记录scroll-record)），切走再切回时中栏恢复原位；首次点击 AT 落点为主 agent 对话。
_Avoid_: 全局对话上下文（单会话时代残留）

## 工具等待指示器（Tool Await Indicator）

**工具等待指示器（Tool Await Indicator）**：
流式轮次以工具调用结束、agent 进入工具执行阶段时，在已接受完毕的正文下方显示的等待动画——三个圆点按顺序渐变透明度。语义：告知用户"正文已输出完毕，agent 正在等待工具调用结果"（工具执行阶段无 UI 事件投递，界面易误判卡死）。触发：桥接层流式循环读到 `AiStreamChunkType.Done` 且 `FinalResponse.ToolCalls` 非空 → Emit `ToolAwaitSignal`；流式条目正文重新流动或条目被替换/移除时消失。实现见 `ConversationListViewModel`。
_Avoid_: 加载动画（spinner，泛义）、等待状态（waiting state，泛义）

## 关联术语（定义归他处）

- **Agent 三状态（Active/Idle/Archived）**：定义见 [CONTEXT-archive.md](../src/CONTEXT-archive.md)「Agent 三状态」，枚举见 `Signals/Dtos.cs` 的 `AgentNodeState`。
- **委托**：领域概念（agent 间委托-汇报机制）；C# 语言层面的委托类型（`Func<>`/`Action<>`）用 **CSDelegate**，不用「委托」。

## Change Log

- 2026-07-19：创建。定义「混合日志流」（grill/ui-visual-polish 需求 grill 裁定：原需求草稿引用「ADR S7」有误，ADR 0033 的 S7 为编辑策略框架，该形态实为决策 7 三栏架构下 S6 的代码现状）。
- 2026-08-10：新增「滚动记录」「距底距离」「黏底」「黏底宽限」四项术语（grill/ui-scroll-record-and-colors：滚动记录 per-agent 化 + 思考区默认黏底与宽限）。
- 2026-08-10：新增「跨块选择」「统一文本流」「延迟启动」三项术语（grill/markdown-render 需求 R5/R6：空白拖拽选中 + 跨块连续选中与 Ctrl+C 复制）。
- 2026-08-11：三项术语替代为「整条文本选择」——IQ7 裁定多控件+模拟选择会与原生指针捕获冲突（实现后破坏选择），改为单 `SelectableTextBlock` 承载整条 markdown，原生跨行/跨段选择。
- 2026-08-18：新增「AT 中心布局」章节（grill/ui-at-center）：「AT 栏」「激活 AT」「归档 AT」「新建任务面板」「per-AT 记忆」五项术语。
