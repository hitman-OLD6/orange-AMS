# 普通模块 public 注册路径与模块分类注册语义

## 状态

已接受（2026-07-03）

## 背景

`ModuleBase.RegisterTo(Agent)` 是 `protected`，只有模块子类内部能调用，且全代码库无调用方——普通模块（直接继承 `ModuleBase` 的模块）实际上没有进入 Agent 容器的入口。核心/框架模块走 `Agent.RegisterCoreFrameworkModule`（internal，调 `CreateSystems`），桥接模块走 `RegisterBridgeModule`（public，调 `CreateSystems`）。

普通模块需要在运行时动态注册（如 `FileWindowModule` 每次打开文件窗口创建一个实例）。原 `protected RegisterTo` 限制了外部注册，违背「模块是纯数据容器 + 服务提供者」的设计——模块应能被外部合法注册。

## 决策

在 `ModuleBase` 上新增 `public void Register(Agent agent)`，内部做合法性校验后调用现有 `protected RegisterTo(agent)`。确立模块三类注册路径与分类语义：

| 模块类别 | 注册路径 | 调用 CreateSystems | 生命周期 |
|----------|----------|-------------------|----------|
| 核心/框架模块 | `Agent.RegisterCoreFrameworkModule`（internal） | 是 | 构造期绑定 |
| 桥接模块 | `Agent.RegisterBridgeModule`（public） | 是 | 运行时应用挂载 |
| 普通模块 | `ModuleBase.Register`（public） | 否 | 运行时按需注册 |

合法性校验三道：

1. `agent != null` → `ArgumentNullException`
2. `Owner == null` → 已注册则 `InvalidOperationException`（防双重注册 / 跨 Agent 重注册）
3. **类型门禁**：拒绝 `CoreModuleBase` / `FrameworkModuleBase` / `BridgeModuleBase` 子类（它们有专属路径会调 `CreateSystems`，走普通路径会静默丢失 System）

普通路径**不**调 `CreateSystems`——普通模块是「纯数据 + 贡献者服务」（通过 `IContextContributor` / `IToolVisibilityContributor` 提供服务），不通过 System 提供业务逻辑。System 专属于核心/框架/桥接模块。

同时新增 `Agent.RemoveModule(IModule)`（从容器列表 + 类型字典移除，不碰 `AttachedSystems`）与 `ContextManagerModule.UnregisterContributor` / `ToolRegistryModule.UnregisterVisibilityContributor`，支持动态模块完整注销。

## 考虑的替代方案

- **新增独立的 `RegisterDynamicModule` 概念**：被否决——普通模块注册应是统一路径，不应为 `FileWindowModule` 单立概念。
- **把 `RegisterBridgeModule` 泛化为 `RegisterModule(ModuleBase, bool createSystems)`**：被否决——桥接模块是独立第四类，不应与普通模块混用入口。
- **普通路径也调 `CreateSystems`**：被否决——模糊模块分类语义，普通模块按定义无 System。

## 后果

- `ModuleBase.RegisterTo` 从死代码变为有 public 入口调用的原语
- 普通模块分类语义明确：纯数据 + 贡献者服务，无 System
- `FileWindowModule` 经 `module.Register(agent)` + 两个贡献者注册进入三处；`CloseFileWindow` 从三处注销
- `src/CONTEXT.md` 普通模块描述需精确化（注册到 Agent 容器，贡献者注册是独立关注点）
