# Orange.Ams.Assets 子领域术语表

本文件是 `src/Assets/` 领域的术语表（glossary），对齐项目"子领域 CONTEXT"惯例。实现依据见 `docs/引擎与版本双层架构/`。

## 术语

**资产管理器（Asset Manager）**：
框架级静态服务类（`AssetManager`），统一管理所有资产类型（Role/委托/汇报/schema/工具）的加载/重载与合法性检测。维护**静态资产注册表**与**运行时资产注册表**双注册表模型：资产包加载/卸载、版本切换修改静态注册表；静态注册表确定后按顺序重新加载生成运行时注册表（生效集合）。引擎启动前收集所有资产（扫描 `.ams/versions/` + `.ams/packages/`）→ 按顺序加载 → 生成运行时注册表。同 ID 定义冲突允许重载（后加载覆盖）。配合 UI 显式"重新加载资产"触发（不自动）。
_Avoid_: 版本管理器（此名会弱化"双注册表 + 多资产类型统一管理"语义）

**资产版本（Asset Version）**：
资产包/版本级版本号 `X.Y`——X = 框架引擎兼容版本（必须与框架版本一致），Y = 自由版本号（标识套件/版本名）。

**子资产版本（Sub-asset Version）**：
子资产条目级版本号 `X.Y.Z`——前两段与所属资产包/版本一致，Z = 本地版本号。

**资产包（Asset Package）**：
插件语义的可热插拔资产集合（`kind = package`），可包含 Role/委托定义、委托/汇报 schema 表单、工具声明。版本是资产包的重量级特例（`kind = version`，一次一个、激活、携带保证运行的资产）。目录 `.ams/packages/<packageId>/`，结构同版本（manifest.json + roles/ + delegations/ + reports/ + prompts/，可含 tools/）。依赖问题不自动解析，依靠错误分析 + 用户自行解决。
_Avoid_: 插件包（歧义）

**资产包注册表（Asset Registry File）**：
`.ams/asset-registry.json` JSON 文件。框架不直接扫描资产包目录，只读此注册表（配置引用），资产包在其中声明加载顺序；UI 内置修改逻辑维护注册表。兼容"资产包拓展/补丁语义"（顺序靠后者覆盖靠前者）。

**三级错误处理（Three-level Error Handling）**：
版本/资产包加载时的合法性检测分级（R1b）：**Warning**——Role 声明委托依赖缺少 → 记录警告 + 忽略错误数据；**Error**——委托依赖的 Role 缺失 → 报错 + 禁用该委托；**Failure**——更严重的阻断 bug → 中断加载并退出。另含工具绑定警告（引擎/动态/跳过分类，`ToolBindingService.BindEnabledPackages`）。

**hook 脚本接入点（Hook Script）**：
委托定义携带的可为空 hook 脚本引用（多个触发点）：主逻辑在特定生命周期点调用 hook，hook 负责收集、编译、运行脚本（.csx，调用约定方法）。hook 位置是框架源代码固定接入点，新增 hook 需改引擎源代码。解决 `OnChildAgentCreated` 等代码回调无法 JSON 化的矛盾（R1c）。

**动态提示词模块（Dynamic Prompt Module）**：
sealed 上下文贡献者（`DynamicPromptModule`，`[ContextContributor(200)]` record/片段注入层），内部持有一个 .csx 脚本（严格一模块对一脚本）：build 时首次惰性编译脚本，调用脚本约定 `Build(Agent)` 方法获取上下文操作（可返回 `IEnumerable<ContextOperation>` 或 `ContextOperationContainer`，模块负责链式调用与合并），脚本可访问完整 Agent 引用（自由逻辑）。委托定义资产新增 `dynamicPromptScript` 字段（单值相对路径，与 `hooks` 平级，`AssetManager` 加载时按资产根目录解析为绝对路径；缺失/越界 → Warning + 置 null），子 agent 初始化 hook（`hooks.onChildCreated`）脚本创建模块实例并注册为上下文贡献者（含幂等守卫：读档恢复场景模块已由 `ArchiveSystem` 恢复则跳过）。编译失败置标记降级为不贡献（不重试），Build 执行异常不阻断上下文构建。归档持久化脚本绝对路径，读档后惰性编译。与提示词片段系统并存互补（静态文本用 JSON 片段，动态逻辑用 csx）。详见 `docs/动态提示词模块/`。

**提示词片段（Prompt Fragment）**：
静态提示词的外部存储单元，一个语义文本块 = 一个片段。JSON 文件承载（metadata + content 一文件，一文件多正式版本），随版本/资产包 `prompts/` 目录分发（不再独立外置）。片段按注册表注册名命名（Role 用 RoleId，委托用 TypeId）。详见 [`src/CONTEXT.md`](../CONTEXT.md) 提示词片段系统章节。
_Avoid_: 上下文 `Fragment`（此名专指上下文构建管线中的文本包装单元）

**提示词片段管理器（Prompt Fragment Manager）**：
框架级管理器（`PromptFragmentManager`），维护片段来源与缓存：`OnAssetsReloaded` 时按"激活版本 → 资产包"顺序预注册来源；`GetText` 从片段文件读取当前版本文本（含兜底片段集回退）；提供写回与草稿→定稿（版本 X3 递增）。加载/清理/使用模式详见 [`src/CONTEXT.md`](../CONTEXT.md)。

**提示词片段版本（Prompt Fragment Version）**：
单片段版本号 X.X.X 三字段（X1 = 框架兼容版本 / X2 = 成套片段集版本 / X3 = 本地优化版本）。详见 [`src/CONTEXT.md`](../CONTEXT.md)。

**严格资产模式（Strict Asset Mode）**：
`AssetManagerOptions.StrictAssetMode`（bool）配置，控制重载时版本号校对（R1g）：开启=资产 X.Y 与当前不同 → 要求重启（重启后缓存清空，所有资产重新加载）；关闭=接受 Y 不同、X（框架兼容版本）相同即合并加载。版本号相同（严格）或 X 相同（非严格）时：提示词跟着缓存走（缓存未清继续用）；定义数据新实例用新数据；运行时逻辑不缓存、换成新的。

**内置版本（Built-in Version）**：
引擎硬编码的兜底版本（版本号 1.0，内容 = 现有全部业务定义 + 提示词 + 业务工具）。启动时若无可加载版本 → 生成内置版本到 `.ams/versions/1.0/` 落盘 → 提示重启；重启后从文件版本加载进入正常流程。随框架升级同步更新（兜底语义）。生成器：`tools/GenerateBuiltinVersion/`。

**入口 Role（Entry Role）**：
版本声明中可用于生成主 agent 的 Role 列表（`RoleDefinition.IsEntryRole`）。UI 新建 agent 界面显示当前激活版本所有可用作主 agent 的 Role，供用户选择。

**工具绑定（Tool Binding）**：
资产包/版本 `manifest.tools` 声明的工具包绑定到框架执行链：引擎内置包（basis/ams）经 `EngineToolCatalog` 反射扫描；动态工具包（`.ams/packages/` 下含 package.json 的 csx/dll 包）经 `ToolPackageService.LoadPackage` 编译加载并注册到 `FrameworkToolRegistry` + `ToolPackageRegistry.BindExecutable`（层2）。资产重载后经 `OrangeApp.RebindTools` 重绑定（机制必需工具保留，业务工具按新 `EnabledToolPackages` 重建）。`ToolBindingService` 持有动态包会话（collectible ALC）防回收。详见 [`src/Tools/CONTEXT.md`](../Tools/CONTEXT.md)。
