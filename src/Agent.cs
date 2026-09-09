using Orange.Ams.Bridges;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Handles;
using Orange.Ams.Modules;
using Orange.Ams.Systems;

namespace Orange.Ams;

/// <summary>
/// Agent 容器——框架内的生命周期单位，持有核心/框架模块的强类型引用，
/// 并作为普通模块的注册容器。由 AgentBuilder 生成，不直接构造。
/// </summary>
public sealed class Agent
{
    /// <summary>
    /// 核心/框架模块注册顺序契约（P4 显式化，消除隐式顺序依赖）。
    /// 完整顺序：Config → Role → Instruction → ContextManager → Conversation → AiService → ToolRegistry → DelegationHandler → Archive → AgentFlow。
    /// - HandleManager 已删除（句柄管理迁移到 [AgentTask]，I7）。
    /// - AgentFlow 最后（其 CreateSystems 强类型引用其余模块的 System，必须最后注册）。
    /// 顺序破坏时 AgentFlowModule.CreateSystems 的 fail-fast 错误信息引用此常量。
    /// </summary>
    internal const string RegistrationOrderContract =
        "核心/框架模块注册顺序契约：Config → Role → Instruction → ContextManager → Conversation → AiService → ToolRegistry → DelegationHandler → Archive → AgentFlow。AgentFlow 最后（依赖其余模块 System 已创建）。";

    private readonly List<IModule> _modules = new();
    private readonly Dictionary<Type, List<IModule>> _modulesByType = new();
    private bool _isDestroyed;
    private readonly bool _isLoading;

    /// <summary>Agent 全局唯一标识。构造时生成，注册到 AgentRegistry。</summary>
    public Guid Id { get; }

    /// <summary>
    /// 是否为主 agent（直接与用户交涉的入口 agent）。
    /// 主 agent 由 CreateMainAgent/LoadMainAgent 创建后置 true；子 agent（含读档唤醒）默认 false。
    /// 工作区模块按此标志选择注入的主/子工作区文档声明表。
    /// </summary>
    public bool IsMainAgent { get; internal set; }

    /// <summary>是否已销毁（internal，供核心入口守卫读取）。</summary>
    internal bool IsDestroyed => _isDestroyed;

    /// <summary>配置模块（核心）。Destroy 后置 null。</summary>
    public ConfigModule? Config { get; private set; }

    /// <summary>角色模块（核心）。Destroy 后置 null。</summary>
    public RoleModule? Role { get; private set; }

    /// <summary>指令模块（核心）。Destroy 后置 null。</summary>
    public InstructionModule? Instruction { get; private set; }

    /// <summary>上下文管理模块（核心）。Destroy 后置 null。</summary>
    public ContextManagerModule? ContextManager { get; private set; }

    /// <summary>对话历史模块（核心）。Destroy 后置 null。</summary>
    public ConversationModule? Conversation { get; private set; }

    /// <summary>AI 服务模块（框架）。Destroy 后置 null。</summary>
    public AiServiceModule? AiService { get; private set; }

    /// <summary>工具注册模块（框架）。Destroy 后置 null。</summary>
    public ToolRegistryModule? ToolRegistry { get; private set; }

    /// <summary>委托处理模块（框架，D13：必填）。Destroy 后置 null。</summary>
    public DelegationHandlerModule? DelegationHandler { get; private set; }

    /// <summary>句柄中心（agent 任务，I1）——主 agent 由 app 层创建注入；子 agent 继承父 AT 引用。Destroy 后置 null。</summary>
    public AgentTask? AgentTask { get; internal set; }

    /// <summary>本 agent 的主句柄（I10）——运行入口 RunAsync(handle) 注入；根句柄由 AT 持有、子句柄由后端创建时指向它。</summary>
    public AgentHandle? MainHandle { get; internal set; }

    /// <summary>归档模块（框架，ADR 0025：必填）。Destroy 后置 null。</summary>
    public ArchiveModule? Archive { get; private set; }

    /// <summary>Agent 流程模块（核心，最后注册）。Destroy 后置 null。</summary>
    public AgentFlowModule? AgentFlow { get; private set; }

    /// <summary>
    /// 构造 Agent。由 AgentBuilder 生成，不直接调用。
    /// 构造时生成 Id 并注册到 AgentRegistry。
    /// </summary>
    internal Agent(AgentOptions options) : this(options, Guid.NewGuid(), isLoading: false, skipRegistry: false)
    {
    }

    /// <summary>
    /// 读档用构造重载——注入存档 Id 绕过 Guid.NewGuid，isLoading 控制条件性普通模块注册。
    /// </summary>
    /// <param name="options">Agent 生成参数（含 10 个核心/框架模块空壳）。</param>
    /// <param name="existingId">存档中的 Agent Id。</param>
    /// <param name="isLoading">是否读档模式（跳过条件性普通模块注册）。</param>
    /// <param name="skipRegistry">是否跳过 AgentRegistry 注册（孤儿 agent 查看看档用，默认 false）。</param>
    internal Agent(AgentOptions options, Guid existingId, bool isLoading, bool skipRegistry = false)
    {
        Id = existingId;
        _isLoading = isLoading;

        Config = options.Config;
        Role = options.Role;
        Instruction = options.Instruction;
        ContextManager = options.ContextManager;
        Conversation = options.Conversation;
        AiService = options.AiService;
        ToolRegistry = options.ToolRegistry;
        DelegationHandler = options.DelegationHandler;
        Archive = options.Archive;
        AgentFlow = options.AgentFlow;

        // 注册顺序契约（P4 显式化）：见 RegistrationOrderContract 常量。顺序破坏时 AgentFlowModule.CreateSystems 抛错提示。
        RegisterCoreFrameworkModule(Config!);
        RegisterCoreFrameworkModule(Role!);
        RegisterCoreFrameworkModule(Instruction!);
        RegisterCoreFrameworkModule(ContextManager!);
        RegisterCoreFrameworkModule(Conversation!);
        RegisterCoreFrameworkModule(AiService!);
        RegisterCoreFrameworkModule(ToolRegistry!);
        RegisterCoreFrameworkModule(DelegationHandler!);
        RegisterCoreFrameworkModule(Archive!);
        RegisterCoreFrameworkModule(AgentFlow!);

        // 自动注册上下文贡献者：Role → Instruction → Conversation
        ContextManager!.RegisterContributor(Role!);
        ContextManager!.RegisterContributor(Instruction!);
        ContextManager!.RegisterContributor(Conversation!);

        // 委托门户（R10）：也是上下文贡献者（服务类委托汇报 + 子句柄元数据一览，
        // [ContextContributor(130)] 参与排序）。句柄中心重构丢失此注册导致门户 Build 永不被调用
        // （父 agent 读档后无句柄元数据定位子 agent、无服务类委托汇报，2026-08-16 二次回炉修复）。
        // 无 AT/主句柄时门户 Build 空数据自然空转（GetActiveDelegationHandles/GetChildren 均判空跳过），无害。
        ContextManager!.RegisterContributor(DelegationHandler!);

        // 自动注册工具可见性贡献者（ADR 0041 收紧动态许可）：仅 Role 白名单（三白名单并集）作基线。
        // 其余门控贡献者（FileWindow/FileHistory/委托/阶段/grill 等）已静态化——工具拆入包，Role 声明获得。
        // 动态贡献者仅剩：MCP（McpLoader 注册）、动态包（DynamicToolModule）、工具没收（ReportExtractionModule）。
        ToolRegistry!.RegisterVisibilityContributor(Role!);

        // S10：自动注册常驻普通模块（压缩机制基础设施）
        if (!_isLoading)
        {
            var hardInfo = new Modules.HardInfoTableModule();
            var recordPostProcess = new Modules.RecordPostProcessModule();

            hardInfo.Register(this);
            recordPostProcess.Register(this);

            ContextManager!.RegisterContributor(hardInfo);
            ContextManager!.RegisterContributor(recordPostProcess);

            // 通配屏蔽：ContextManagerRole 的 record 仅 ContextManagerRole 自己可见，其他 Role 的 record 均保留。
            // 默认屏蔽逻辑已内置于 RecordPostProcessModule._defaultHandler。
            // 按需注册的 role handler（如压缩包装）经 RegisterRoleHandler 注册。

            // 文件历史模块（文件编辑撤销机制，默认启用）
            var fileHistory = new Modules.FileHistoryModule();
            fileHistory.Register(this);
        }

        // ADR 0029：ConfigSystem 首次合并延迟到 Agent 构造末尾（所有模块注册后）。
        // 读档模式跳过（用内联快照，ConfigModule.ReadArchive 已恢复 _configs）。
        if (!_isLoading)
        {
            Config?.ConfigSystem?.InitialMerge();
        }

        // 项目模式（框架级全局开关）：统一向所有 agent（主/子/读档重建）注册工作区模块。
        // 工作区模块自身不读取 projectMode——开关由此处注册时机控制。
        RegisterWorkspaceModuleIfEnabled();

        // 注册到全局表（所有字段/模块初始化完成后，保证树构建时 Role 等已就绪）
        // 孤儿 agent（查看看档，skipRegistry=true）跳过注册，由归档查看器管理生命周期。
        if (!skipRegistry)
            AgentRegistry.Register(this);
    }

    /// <summary>
    /// 项目模式（框架级全局开关）：统一向所有 agent（主/子/读档重建）注册工作区模块。
    /// 工作区模块自身不读取 projectMode——开关由此处注册时机控制（Config?.ProjectMode）。
    /// 新建路径由 Agent 构造调用；读档路径由 <see cref="Systems.ArchiveSystem.BuildAgentFromArchive"/>
    /// 在 DeserializeModules（ConfigModule.ReadArchive 恢复存档配置快照）之后调用——读档时配置恢复
    /// 晚于 Agent 构造，若仍在构造内判定会因 _configs 为空而漏注册（工作区模块读档注册修复）。
    /// </summary>
    internal void RegisterWorkspaceModuleIfEnabled()
    {
        if (Config?.ProjectMode != true) return;
        if (GetModules<Modules.WorkspaceModule>().Count > 0) return; // 已注册（防御性去重）
        var workspace = new Modules.WorkspaceModule();
        workspace.Register(this);
        ContextManager!.RegisterContributor(workspace);
    }

    /// <summary>
    /// 完全销毁 Agent 及其模块，不可逆。幂等。
    /// 执行四步：(1) 置 _isDestroyed；(2) 遍历模块调 OnDestroy；(3) 清空模块容器 + 强类型属性置 null；(4) 从 AgentRegistry 注销。
    /// </summary>
    public void Destroy()
    {
        if (_isDestroyed)
            return;

        _isDestroyed = true;

        // 递归销毁活跃子 agent（经 AT 句柄树——本 agent 主句柄下的子 agent 句柄，委托后端服务化后不再经模块查找）
        // 两种场景：显式删除 agent / 归档后销毁——均应递归清理子 agent

        if (MainHandle is not null && AgentTask is not null)
        {
            foreach (var handle in AgentTask.Handles.GetChildren<AgentHandle>(MainHandle))
            {
                if (handle.TargetAgentId is not Guid childId)
                    continue;
                var childAgent = AgentRegistry.Get(childId);
                if (childAgent is not null && !childAgent.IsDestroyed)
                {
                    childAgent.Destroy();
                }
            }
        }

        // 快照列表副本，避免遍历中修改
        var modulesSnapshot = _modules.ToList();
        foreach (var module in modulesSnapshot)
        {
            if (module is ModuleBase moduleBase)
                moduleBase.OnDestroy();
        }

        _modules.Clear();
        _modulesByType.Clear();

        Config = null;
        Role = null;
        Instruction = null;
        ContextManager = null;
        Conversation = null;
        AiService = null;
        ToolRegistry = null;
        DelegationHandler = null;
        AgentTask = null;
        MainHandle = null;
        Archive = null;
        AgentFlow = null;

        AgentRegistry.Unregister(Id);
    }

    /// <summary>
    /// 注册核心/框架模块：设置 Owner + 加入容器 + 创建并附加机制。
    /// </summary>
    private void RegisterCoreFrameworkModule(ModuleBase module)
    {
        module.SetOwner(this);
        AddToContainer(module);

        foreach (var system in module.CreateSystems(this))
        {
            module.AttachSystem(system);
        }
    }

    /// <summary>
    /// 注册普通模块到 Agent 容器。由 ModuleBase.RegisterTo 调用。
    /// </summary>
    internal void RegisterModule(IModule module)
    {
        AddToContainer(module);
    }

    /// <summary>
    /// 挂载桥接模块：设置 Owner + 加入容器 + 创建并附加机制。
    /// 供外部应用（Playground/宿主程序）调用。桥接 System 在 CreateSystems 时自行建立 Dataflow 链接。
    /// </summary>
    public void RegisterBridgeModule(BridgeModuleBase module)
    {
        module.SetOwner(this);
        AddToContainer(module);

        foreach (var system in module.CreateSystems(this))
        {
            module.AttachSystem(system);
        }
    }

    /// <summary>
    /// 注册后端模块：设置 Owner + 加入容器 + 创建并附加机制。
    /// internal 可见性，由 DelegationBackendFactory 调用。
    /// 后端模块是第五分类模块（BackendModuleBase），与核心/框架/桥接模块平行。
    /// </summary>
    internal void RegisterBackendModule(BackendModuleBase module)
    {
        module.SetOwner(this);
        AddToContainer(module);

        // 委托后端注册时注入汇报条目的可见性 handler（工厂创建/直接创建/读档三条路径单点触发）
        if (module is DelegationBackendModule dbm)
        {
            var postProcess = GetModule<Modules.RecordPostProcessModule>();
            if (postProcess is not null)
                dbm.RegisterInjectionVisibilityHandler(postProcess);
        }

        // 展示模式：跳过 CreateSystems，不附着后端 System（纯文本容器 + 上下文贡献者）
        if (module is DelegationBackendModule { IsDisplayMode: true })
            return;

        foreach (var system in module.CreateSystems(this))
        {
            module.AttachSystem(system);
        }
    }

    /// <summary>
    /// 将模块加入容器列表和类型索引字典。
    /// </summary>
    private void AddToContainer(IModule module)
    {
        _modules.Add(module);

        var type = module.GetType();
        if (!_modulesByType.TryGetValue(type, out var list))
        {
            list = new List<IModule>();
            _modulesByType[type] = list;
        }
        list.Add(module);
    }

    /// <summary>
    /// 从 Agent 容器注销模块（从列表 + 类型字典移除）。
    /// 不触碰 AttachedSystems——动态普通模块无 System。
    /// </summary>
    public void RemoveModule(IModule module)
    {
        ArgumentNullException.ThrowIfNull(module);

        _modules.Remove(module);

        var type = module.GetType();
        if (_modulesByType.TryGetValue(type, out var list))
        {
            list.Remove(module);
            if (list.Count == 0)
                _modulesByType.Remove(type);
        }
    }

    /// <summary>
    /// 按类型查询单个模块（最早注册的一个）。找不到返回 null。
    /// </summary>
    public T? GetModule<T>() where T : class, IModule
    {
        var type = typeof(T);
        if (_modulesByType.TryGetValue(type, out var list) && list.Count > 0)
        {
            return (T)list[0];
        }
        return null;
    }

    /// <summary>
    /// 按类型查询所有模块。找不到返回空列表。
    /// </summary>
    public IReadOnlyList<T> GetModules<T>() where T : class, IModule
    {
        var type = typeof(T);
        if (_modulesByType.TryGetValue(type, out var list))
        {
            return list.Cast<T>().ToList().AsReadOnly();
        }
        return Array.Empty<T>();
    }

    /// <summary>所有已注册模块（internal，供 ArchiveSystem 遍历序列化）。
    /// 返回快照——模块集合可能被委托后端（Task.Run 上的 ExecuteAsync 注册 contextModule）并发修改，
    /// 直接暴露引用会在遍历（如 ConfigSystem.MergeAll）时抛 Collection was modified（P6 任务 6.6 flaky 根因）。</summary>
    internal IReadOnlyList<IModule> AllModules => _modules.ToList();

    /// <summary>
    /// 扫描所有已注册模块，返回实现了 <see cref="Orange.Ams.Editing.IExternallyEditable"/> 的模块列表。
    /// 供桥接层构建可编辑模块 DTO（ADR 0033）。未实现接口的模块不在列表中。
    /// </summary>
    public IReadOnlyList<Orange.Ams.Editing.IExternallyEditable> GetEditableModules()
    {
        var result = new List<Orange.Ams.Editing.IExternallyEditable>();
        foreach (var module in _modules.ToList())
        {
            if (module is Orange.Ams.Editing.IExternallyEditable editable)
                result.Add(editable);
        }
        return result.AsReadOnly();
    }

    /// <summary>
    /// 扫描所有已注册模块，返回实现了 <see cref="Orange.Ams.Editing.IExternallyDeletable"/> 且类别允许的模块列表。
    /// 类别约束（外部删除接口约定）：仅【普通模块】与【后端模块】可删除，
    /// 核心/框架/桥接模块（agent 身份 / 基础设施 / 宿主交互）即使实现接口也被排除。
    /// 供桥接层构建可删除模块 DTO + 删除门户。
    /// </summary>
    public IReadOnlyList<Orange.Ams.Editing.IExternallyDeletable> GetDeletableModules()
    {
        var result = new List<Orange.Ams.Editing.IExternallyDeletable>();
        foreach (var module in _modules.ToList())
        {
            if (module is Orange.Ams.Editing.IExternallyDeletable deletable
                && module is not CoreModuleBase
                && module is not FrameworkModuleBase
                && module is not BridgeModuleBase)
            {
                result.Add(deletable);
            }
        }
        return result.AsReadOnly();
    }
}
