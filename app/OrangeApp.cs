namespace Orange.Ams.App;

using System.Text.Json.Nodes;

using Orange.Ams;
using Orange.Ams.AiService;
using Orange.Ams.Assets;
using Orange.Ams.Bridges;
using Orange.Ams.Config;
using Orange.Ams.Definitions.BuiltIn;
using Orange.Ams.Handles;
using Orange.Ams.Mcp;
using Orange.Ams.Serialization;
using Orange.Ams.Skills;
using Orange.Ams.Systems;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 框架运行时具象化入口（ADR 0029）。
/// new OrangeApp() 生成实例，Initialize() 初始化框架资源（加载框架级配置 + AI 服务管理器 + archive store）。
/// app 持桥接模块（默认命令行桥接，宿主可替换）。app 与主 Agent 1:1，但主 Agent 非构造时绑定——
/// 用户选择 CreateMainAgent()（新建）或 LoadMainAgent(archiveId)（读档）。
/// app 不含输入循环（输入循环归宿主）。
/// </summary>
public sealed class OrangeApp
{
    /// <summary>app 级配置（框架级配置子类实例）。</summary>
    public OrangeAppConfig Config { get; } = new();

    /// <summary>资产管理器（构造时创建；Initialize 时注入配置初始化）。</summary>
    public AssetManager Assets { get; } = new();

    /// <summary>
    /// 默认桥接工厂（S2，2026-08-24）——主通道新建/激活 AT 时使用的桥接工厂。
    /// 由宿主（UI/Playground）在 Initialize 后设置；未设置时主通道新建/激活会失败（运行期报错，不阻塞编译）。
    /// MainAgentProvision.CreateRequested/ActivateRequested 回调内部使用。
    /// </summary>
    public Func<Agent, BridgeModuleBase>? DefaultBridgeFactory { get; set; }

    /// <summary>AI 服务管理器。</summary>
    public AiServiceManager? AiServiceManager { get; private set; }

    /// <summary>AMS 根目录（Initialize 时解析，供 ReloadAiServices / UI 配置面板复用）。</summary>
    private string? _amsRoot;
    public string? AmsRoot => _amsRoot;

    /// <summary>存档存储后端。</summary>
    public IArchiveStore? ArchiveStore { get; private set; }

    /// <summary>全部主 agent（多 AT，一个主 agent 一个 [AT]）。按创建/读档顺序。</summary>
    private readonly List<Agent> _mainAgents = new();

    /// <summary>主 agent Id -> 桥接模块映射（每 AT 一个桥接，A2 裁定 a）。</summary>
    private readonly Dictionary<Guid, BridgeModuleBase> _bridges = new();

    /// <summary>全部主 agent（多 AT，一个主 agent 一个 [AT]）。</summary>
    public IReadOnlyList<Agent> MainAgents => _mainAgents;

    /// <summary>当前主 agent（兼容单 AT 访问——返回最后创建/读档的存活主 agent）。多 AT 下应改用 <see cref="MainAgents"/>。</summary>
    public Agent? MainAgent => _mainAgents.LastOrDefault(a => !a.IsDestroyed);

    /// <summary>桥接模块（兼容单 AT 访问——返回当前主 agent 的桥接）。多 AT 下应改用 <see cref="GetBridge"/>。</summary>
    public BridgeModuleBase? Bridge => MainAgent is { } m && _bridges.TryGetValue(m.Id, out var b) ? b : null;

    /// <summary>按主 agent Id 查询桥接模块（多 AT 门户）。</summary>
    public BridgeModuleBase? GetBridge(Guid mainAgentId)
        => _bridges.TryGetValue(mainAgentId, out var b) ? b : null;

    /// <summary>按 Id 查询存活的主 agent。</summary>
    public Agent? GetMainAgent(Guid agentId)
        => _mainAgents.FirstOrDefault(a => a.Id == agentId && !a.IsDestroyed);

    /// <summary>是否已初始化。</summary>
    public bool IsInitialized { get; private set; }

    /// <summary>首次启动已生成内置版本 1.0，需重启后业务工具才生效（UI 提示用）。</summary>
    public bool NeedsRestartForVersion { get; private set; }

    /// <summary>生成实例，不初始化资源。</summary>
    public OrangeApp() { }

    /// <summary>
    /// 初始化框架运行时：
    /// 1. 注册框架级配置类型
    /// 2. 加载框架级配置文件
    /// 3. 从配置取 AI 服务目录路径 → 加载 AiServiceManager
    /// 4. 从配置取 archive store 路径 → 创建 IArchiveStore
    /// 5. 注册框架级定义（Role/委托类型）到注册表
    /// 桥接在 CreateMainAgent/LoadMainAgent 时创建并挂载（需 agent 上下文）。
    /// </summary>
    public void Initialize()
    {
        if (IsInitialized)
            throw new InvalidOperationException("OrangeApp 已初始化");

        // 1. 注册框架级配置类型
        FrameworkConfigRegistration.Register();

        // 2. 加载框架级配置文件：仅查 exe 同目录；无配置文件时自动生成默认模板
        //    并以默认配置表运行（生成失败由默认表兜底，不阻塞启动）。
        GlobalConfigManager.Load(Environment.LocateOrCreateConfigFile());
        // 用加载的配置填充 Config
        GlobalConfigManager.GetConfig(OrangeAppConfig.ConfigModuleTypeId, Config);

        // 2.1 设置联网工具可选代理
        WebTools.WebProxy = string.IsNullOrEmpty(Config.WebProxy) ? null : Config.WebProxy;

        // 3. 从配置取 AMS 根目录 → 加载 AiServiceManager
        var amsRoot = Environment.LocateAmsRoot(
            string.IsNullOrEmpty(Config.AmsRootDirectory) ? null : Config.AmsRootDirectory);
        _amsRoot = amsRoot;
        AiServiceManager = new AiServiceManager();
        AiServiceManager.LoadFromDirectory(amsRoot);

        // 4. 从配置取 archive store 路径 → 创建 IArchiveStore
        //    归档与工作区绑定：未配置 archiveStorePath 时复用 workspaceRoot，
        //    并回写 Config.ArchiveStorePath 使属性反映实际使用值。
        var workspaceRoot = Environment.ResolveWorkspaceRoot(Config.WorkspaceRoot);
        var archivePath = Environment.ResolveProjectDataPath(
            Config.ArchiveStorePath, workspaceRoot, "archiveStorePath");
        Config.ArchiveStorePath = archivePath;
        ArchiveStore = new FileSystemArchiveStore(archivePath);

        // 旧管理者归档一次性迁移（S7c，2026-08-24）：.ams/managers/ -> 常规归档（剥离 isManager，可激活复用）
        MigrateLegacyManagers();

        // 确保工作区根目录存在四个工作区文档空白模板（USER/PROJECT/COMMUNICATION/RULE.md）
        Environment.EnsureWorkspaceDocTemplates(workspaceRoot);

        // 5. 注册框架级定义（Role/委托类型）到注册表
        RegisterFrameworkDefinitions(amsRoot);

        // 5.1 资产管理器初始化（扫描版本 + 资产包注册表 + 加载；内置定义经 ReplaceAll 重建，外部资产覆盖）
        var assetRegistryPath = Environment.ResolveProjectDataPath(
            Config.AssetRegistryPath, workspaceRoot, "assetRegistryPath", isPathRootedTolerant: true);
        Assets.Initialize(new AssetManagerOptions
        {
            WorkspaceRoot = workspaceRoot,
            ActiveVersion = Config.ActiveVersion,
            StrictAssetMode = Config.StrictAssetMode,
            AssetRegistryPath = assetRegistryPath,
        });
        if (Assets.NeedsVersionGeneration)
        {
            // 部分 3 接入：内置版本 1.0 生成落盘 + 重启（无版本时业务工具不绑定，重启后生效）
            if (BuiltinVersionProvider.Generate(workspaceRoot))
                NeedsRestartForVersion = true;
            else
                Console.Error.WriteLine("[OrangeApp] 内置版本生成失败，业务工具未启用");
        }
        if (Assets.NeedsRestart)
        {
            // 提示重启（版本号冲突）
        }

        // 5.2 注册框架级全局静态工具：机制必需无条件注册 + 业务工具层1元数据 + 按启用包声明绑定执行
        // B-2 修复：ToolPackageStore.Configure 必须先于 BindEnabledPackages（否则动态包判断回退当前目录，绑定失败仅警告）
        ToolPackageStore.Configure(workspaceRoot);
        RegisterEngineEssentialTools();
        // 项目模式开关：控制工作区文档编辑工具（basis_OpenWorkspaceDoc 等 4 个）是否注册
        ToolBindingService.ProjectModeEnabled = Config.ProjectMode;
        RegisterBusinessToolMetadata();
        var toolWarnings = new List<string>();
        ToolBindingService.BindEnabledPackages(Assets.EnabledToolPackages, toolWarnings);
        foreach (var warning in toolWarnings)
            Console.Error.WriteLine($"[OrangeApp] 工具绑定警告: {warning}");

        // 5.2.1 资产重载后重新绑定工具（part6 阶段 1：P3 仅 Initialize 绑定一次的缺口）。
        // 必须在初始绑定完成后订阅——Assets.Initialize 内部首次 Reload 已触发 AssetsReloaded，
        // 若在初始化前订阅会先于注册/绑定执行导致重复绑定异常（part6 G2-a）。
        Assets.AssetsReloaded += RebindTools;

        // 5.2 自动创建 .ams/skills 目录 + 启动 Skill 扫描器（后台轮询，首次立即扫描）
        var skillsDir = Path.Combine(workspaceRoot, ".ams", "skills");
        Directory.CreateDirectory(skillsDir);
        var skillScanner = new SkillScanner(workspaceRoot);
        skillScanner.Start();
        SkillRegistry.Scanner = skillScanner;

        // 5.3 工具包磁盘层（.ams/packages）+ 注册动态 loader + 默认注册磁盘包元数据（I4/G2）
        ToolLoaderRegistry.Register(ToolSourceType.Script, new ScriptToolLoader());
        ToolLoaderRegistry.Register(ToolSourceType.Assembly, new AssemblyToolLoader());
        ToolPackageStore.ScanAndRegisterAll();

        // 6. 加载归档索引（index.json），不存在或损坏时扫描目录重建
        LoadOrRebuildArchiveIndex();

        // 6.1 注册反思回调（宿主处理反思 agent 的生成/启动/销毁——工具不直接操作 agent 生命周期）
        ReflectionRuntime.StartRequested = (archiveId, questionPrompt) => { StartReflection(archiveId, questionPrompt); };
        ReflectionRuntime.FinishRequested = StopReflection;

        // 6.2 注册主通道供应回调（S2：主通道新建/激活 AT 经此回调，使用宿主设置的 DefaultBridgeFactory）
        MainAgentProvision.CreateRequested = roleId =>
        {
            if (DefaultBridgeFactory is null)
                throw new InvalidOperationException("主通道新建入口未设置 DefaultBridgeFactory（宿主须在 Initialize 后设置）");
            var agent = CreateMainAgent(roleId, bridgeFactory: DefaultBridgeFactory);
            // 启动桥接流程（对称 ActivateMainAgentArchive）——否则主 agent 流程永不启动，
            // 委托注入的 SubmitSystemInput 暂存不冲洗，目标主 agent 永远不处理该委托（F1 修复）。
            GetBridge(agent.Id)?.Start(CancellationToken.None);
            return agent;
        };
        MainAgentProvision.ActivateRequested = agentId =>
        {
            if (DefaultBridgeFactory is null)
                throw new InvalidOperationException("主通道激活入口未设置 DefaultBridgeFactory（宿主须在 Initialize 后设置）");
            var index = ArchiveStore?.LoadIndex();
            var entry = index?.MainAgents.FirstOrDefault(e => e.AgentId == agentId);
            if (entry is null || string.IsNullOrEmpty(entry.LatestArchiveId))
                return null;
            return ActivateMainAgentArchive(entry.LatestArchiveId, DefaultBridgeFactory, CancellationToken.None);
        };

        IsInitialized = true;
    }

    /// <summary>
    /// 配置重载：重读框架级配置文件 → 回填 Config → 刷新所有活跃 agent 配置快照。
    /// 仅主界面可发起（对话运行中不调用）。部分配置（amsRootDirectory/activeVersion/archiveStorePath 等）
    /// 重载后仅刷新配置快照，不重建已初始化的运行时对象，需重启才完全生效。
    /// </summary>
    public void ReloadConfig()
    {
        EnsureInitialized();

        GlobalConfigManager.Reload();
        GlobalConfigManager.GetConfig(OrangeAppConfig.ConfigModuleTypeId, Config);
        WebTools.WebProxy = string.IsNullOrEmpty(Config.WebProxy) ? null : Config.WebProxy;

        foreach (var agent in AgentRegistry.GetAll())
        {
            agent.Config?.ConfigSystem?.Reload();
        }
    }

    /// <summary>AI 服务重载：原地重建（失败抛异常保留旧池）。</summary>
    public void ReloadAiServices()
    {
        EnsureInitialized();
        if (AiServiceManager is null || _amsRoot is null)
            throw new InvalidOperationException("AI 服务管理器未初始化");
        AiServiceManager.ReloadFromDirectory(_amsRoot);
    }

    /// <summary>加载归档索引。index 不存在/损坏时扫描目录重建。游离归档（目录有存档但 index 无记录）兜底纳入。</summary>
    private void LoadOrRebuildArchiveIndex()
    {
        if (ArchiveStore is null)
            return;

        var index = ArchiveStore.LoadIndex();
        if (index is null)
        {
            // index 不存在或损坏 -> 重建
            index = ArchiveStore.RebuildIndex();
            ArchiveStore.SaveIndex(index);
            return;
        }

        // index 存在 -> 检测游离归档（目录有但 index 无）
        var knownAgentIds = new HashSet<Guid>(index.MainAgents.Select(e => e.AgentId));
        var rebuilt = ArchiveStore.RebuildIndex();
        var added = false;
        foreach (var entry in rebuilt.MainAgents)
        {
            if (!knownAgentIds.Contains(entry.AgentId))
            {
                index.MainAgents.Add(entry);
                added = true;
            }
        }
        if (added)
            ArchiveStore.SaveIndex(index);
    }

    /// <summary>获取所有主 agent 归档列表（供 UI 列表展示）。</summary>
    public IReadOnlyList<MainAgentEntry> GetMainAgentArchives()
    {
        EnsureInitialized();
        return ArchiveStore?.LoadIndex()?.MainAgents ?? new List<MainAgentEntry>();
    }

    /// <summary>删除指定主 agent 的整个归档目录 + 从 index 移除。重试 3 次，失败返回 false。</summary>
    public bool DeleteMainAgentArchive(Guid mainAgentId)
    {
        EnsureInitialized();
        if (ArchiveStore is null)
            return false;

        // 重试 3 次
        for (int i = 0; i < 3; i++)
        {
            if (ArchiveStore.DeleteMainAgentArchive(mainAgentId))
            {
                // 删除成功 -> 从 index 移除
                var index = ArchiveStore.LoadIndex();
                if (index is not null)
                {
                    index.MainAgents.RemoveAll(e => e.AgentId == mainAgentId);
                    ArchiveStore.SaveIndex(index);
                }
                return true;
            }
            // 等待后重试
            System.Threading.Thread.Sleep(100 * (i + 1));
        }
        return false;
    }

    // ═══════════════════════════════════════════
    //  孤儿 agent 管理（归档查看器专用）
    // ═══════════════════════════════════════════

    private readonly Dictionary<string, Agent> _orphanAgents = new();
    private readonly Dictionary<string, ArchiveReason> _orphanArchiveReasons = new();

    // 反思 agent 管理（提示词优化闭环；生成后运行，结束后销毁，不归档）
    private readonly Dictionary<Guid, Agent> _reflectionAgents = new();
    private readonly Dictionary<Guid, CancellationTokenSource> _reflectionCts = new();

    /// <summary>打开归档查看（生成孤儿 agent）。已打开则返回已有。</summary>
    public Agent? OpenArchiveForView(string archiveId)
    {
        if (ArchiveStore is null) return null;
        if (_orphanAgents.TryGetValue(archiveId, out var existing))
            return existing;
        try
        {
            var orphan = Systems.ArchiveSystem.CreateOrphanAgent(ArchiveStore, archiveId);
            _orphanAgents[archiveId] = orphan;
            _orphanArchiveReasons[archiveId] = ArchiveReason.ExternalRequest;
            return orphan;
        }
        catch { return null; }
    }

    /// <summary>关闭孤儿 agent（销毁 + 移除）。</summary>
    public void CloseOrphanAgent(string archiveId)
    {
        if (!_orphanAgents.TryGetValue(archiveId, out var orphan)) return;
        _orphanAgents.Remove(archiveId);
        _orphanArchiveReasons.Remove(archiveId);
        if (!orphan.IsDestroyed)
            orphan.Destroy();
    }

    /// <summary>查询孤儿 agent。</summary>
    public Agent? GetOrphanAgent(string archiveId)
        => _orphanAgents.TryGetValue(archiveId, out var orphan) ? orphan : null;

    /// <summary>保存孤儿 agent 编辑后写回存档。返回新 archiveId。</summary>
    public string? SaveOrphanArchive(string archiveId)
    {
        if (!_orphanAgents.TryGetValue(archiveId, out var orphan)) return null;
        if (orphan.IsDestroyed) return null;
        if (ArchiveStore is null) return null;
        try
        {
            var reason = _orphanArchiveReasons.GetValueOrDefault(archiveId, ArchiveReason.ExternalRequest);
            var newArchiveId = Systems.ArchiveSystem.ArchiveOrphan(ArchiveStore, orphan, archiveId, reason);
            _orphanAgents.Remove(archiveId);
            _orphanArchiveReasons.Remove(archiveId);
            _orphanAgents[newArchiveId] = orphan;
            _orphanArchiveReasons[newArchiveId] = reason;
            return newArchiveId;
        }
        catch { return null; }
    }

    /// <summary>
    /// 新建主 Agent：
    /// 1. 组装 10 核心模块（ConfigModule 等）
    /// 2. AgentBuilder.Create(options)
    /// 3. 注册 TaskConfigModule 到主 Agent（任务级源头）
    /// 4. 工具反射扫描注册（BasicTools/DelegationTools）
    /// 5. 挂载桥接到主 Agent
    /// 6. 赋值 MainAgent
    /// </summary>
    /// <param name="roleDefinitionId">Role 定义 ID，null 默认 AdapterRole。</param>
    /// <param name="enableGrillMode">是否启用 grill 模式（初始化 DocManagerModule）。</param>
    /// <param name="bridgeFactory">桥接工厂，接收已创建的 agent，返回桥接模块实例。不同宿主注入不同桥接（Playground 注入 Console，UI 注入 Avalonia）。</param>
    public Agent CreateMainAgent(
        string? roleDefinitionId = null,
        bool enableGrillMode = false,
        Func<Agent, BridgeModuleBase>? bridgeFactory = null)
    {
        EnsureInitialized();

        ArgumentNullException.ThrowIfNull(bridgeFactory);

        // 选择 Role：显式指定优先；否则取激活版本入口 Role 首个；均无则回退内置 AdapterRole（P7f）
        var roleId = roleDefinitionId
            ?? (Assets.EntryRoles.Count > 0 ? Assets.EntryRoles[0].RoleId : null)
            ?? nameof(AdapterRole);
        var roleDefinition = RoleDefinitionRegistry.Get(roleId)
            ?? throw new InvalidOperationException($"Role '{roleId}' 未注册");
        var role = RoleModule.CreateFrom(roleDefinition);

        // 组装 10 核心模块
        var config = new ConfigModule();
        var instruction = new InstructionModule();
        var contextManager = new ContextManagerModule();
        var conversation = new ConversationModule();
        var aiService = new AiServiceModule(AiServiceManager!);
        aiService.EnableStreaming = Config.EnableStreaming;
        var toolRegistry = new ToolRegistryModule();
        var delegationHandler = new DelegationHandlerModule();
        var archive = new ArchiveModule(ArchiveStore!);
        var agentFlow = new AgentFlowModule();

        var options = new AgentOptions(
            config, role, instruction, contextManager, conversation,
            aiService, toolRegistry, delegationHandler, archive, agentFlow);

        // 创建 Agent
        var agent = AgentBuilder.Create(options);
        agent.IsMainAgent = true;
        // I1：AT 由 app 层创建注入主 agent（AT 创建根句柄并持有，作为句柄中心）
        agent.AgentTask = new AgentTask(agent);

        // 注册 TaskConfigModule 到主 Agent（任务级源头）
        // grill 模式：参数显式传入 OR 配置文件 enableGrillMode=true（任意一个即可）
        var effectiveGrillMode = enableGrillMode || Config.EnableGrillMode;
        var taskConfig = new TaskConfigModule { EnableGrillMode = effectiveGrillMode };
        taskConfig.Register(agent);

        // ADR 0029：TaskConfigModule 注册后 Remerge——首次合并时 TaskConfigModule 未注册，
        // 任务级层不可用。现在任务级源头已注册，重新合并补任务级层。
        agent.Config?.ConfigSystem?.Remerge();

        // grill 模式：初始化 DocManagerModule
        if (effectiveGrillMode)
        {
            var workspaceRoot = Environment.ResolveWorkspaceRoot(Config.WorkspaceRoot);

            // 创建项目级 CONTEXT 根目录 + 空 CONTEXT-MAP.md
            var contextDir = Path.Combine(workspaceRoot, ".ams", "context");
            new ContextFileService().EnsureContextRoot(contextDir);

            // 注册 DocManagerModule 到主 agent（管理文档目录 + 注册表 + 位置提示注入）
            var docManager = DocManagerModule.CreateForMainAgent(workspaceRoot, agent.Id.ToString());
            docManager.Register(agent);
            agent.ContextManager!.RegisterContributor(docManager);

            // ContextPromptModule（Role 白名单含 CONTEXT 工具时注册）
            ContextPromptModule.RegisterIfNeeded(agent);
        }

        // P5-UI-2 下沉：入口 Role 声明 PhaseConfig 时自动注册 PlanDocumentModule + PhaseManagementModule
        // （原 UI SelectAgent / Playground LppSelected 手动注册，统一收敛到此）
        if (roleDefinition.PhaseConfig is { } phaseConfig)
        {
            var planModule = new PlanDocumentModule();
            planModule.Register(agent);
            agent.ContextManager!.RegisterContributor(planModule);

            var phaseMgmt = new PhaseManagementModule(phaseConfig);
            phaseMgmt.Register(agent);
            agent.ContextManager!.RegisterContributor(phaseMgmt);
        }

        // 主 agent 间委托通道能力统一注册（S1）：空壳多委托容器 + grill 模块 + 常驻工具 Extra 注入
        RegisterMainAgentDelegationCapabilities(agent);

        // 工具：从全局注册表全量拉取框架级全局静态工具
        agent.ToolRegistry!.LoadFrameworkTools();

        // 挂载桥接（工厂注入，agent 已创建后挂载，CreateSystems 需 agent 上下文）
        var bridge = bridgeFactory(agent);
        agent.RegisterBridgeModule(bridge);
        _mainAgents.Add(agent);
        _bridges[agent.Id] = bridge;
        return agent;
    }

    /// <summary>
    /// 读档主 Agent：
    /// 1. AgentBuilder.Load(archiveId, ArchiveStore)
    /// 2. 注入工具 + AiServiceManager（读档后注入）
    /// 3. 挂载桥接
    /// 4. 赋值 MainAgent
    /// </summary>
    public Agent LoadMainAgent(string archiveId, Func<Agent, BridgeModuleBase>? bridgeFactory = null)
    {
        EnsureInitialized();

        ArgumentNullException.ThrowIfNull(bridgeFactory);

        var agent = AgentBuilder.Load(archiveId, ArchiveStore!);
        agent.IsMainAgent = true;
        // I1：AT 由 app 层创建注入主 agent
        agent.AgentTask = new AgentTask(agent);

        // R11/S19：主 agent 读档恢复句柄元数据（BuildAgentFromArchive 用 toolSourceAgent=null 会跳过恢复，
        // 新 AT 的 ArchiveManager 需从存档恢复子句柄元数据，供根句柄 Restore 递归读档子 agent、父 agent 定位子 agent 存档）。
        if (ArchiveStore is not null)
            Systems.ArchiveSystem.LoadMainAgentHandleMetadata(ArchiveStore, archiveId, agent.AgentTask.ArchiveManager);

        // 注入工具 + AiServiceManager（读档后注入）
        InjectRuntimeDependencies(agent);

        // 主 agent 间委托通道能力统一注册（S1）：空壳多委托容器 + grill 模块 + 常驻工具 Extra 注入
        RegisterMainAgentDelegationCapabilities(agent);

        // 挂载桥接（工厂注入，读档重建后挂载）
        var bridge = bridgeFactory(agent);
        agent.RegisterBridgeModule(bridge);
        _mainAgents.Add(agent);
        _bridges[agent.Id] = bridge;
        return agent;
    }

    /// <summary>启动桥接 + 核心流程（阻塞直到取消）。</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        EnsureInitialized();
        if (MainAgent is null)
            throw new InvalidOperationException("主 Agent 未绑定，请先 CreateMainAgent 或 LoadMainAgent");
        if (Bridge is null)
            throw new InvalidOperationException("桥接未挂载");

        await Bridge.RunAsync(ct).ConfigureAwait(false);
    }

    /// <summary>替换桥接模块。</summary>
    public void ReplaceBridge(BridgeModuleBase newBridge)
    {
        ArgumentNullException.ThrowIfNull(newBridge);
        EnsureInitialized();
        if (MainAgent is null)
            throw new InvalidOperationException("主 Agent 未绑定");

        // 注销旧桥接（如果有）
        if (_bridges.TryGetValue(MainAgent.Id, out var oldBridge))
        {
            MainAgent.RemoveModule(oldBridge);
            _bridges.Remove(MainAgent.Id);
        }

        MainAgent.RegisterBridgeModule(newBridge);
        _bridges[MainAgent.Id] = newBridge;
    }

    /// <summary>
    /// 销毁全部主 Agent + 清理资源（R6 关闭语义）。Q11/S8：先清理桥接（取消全局事件订阅），再销毁 agent。
    /// 多 AT：对全部活跃主 agent 执行 stop + 归档 + 销毁（未完成句柄元数据入自动激活列表，读档断点续跑）。
    /// </summary>
    public void Shutdown()
    {
        // 清理反思 agent（不归档，直接销毁）
        foreach (var cts in _reflectionCts.Values)
            cts.Cancel();
        foreach (var reflection in _reflectionAgents.Values)
        {
            if (!reflection.IsDestroyed)
                reflection.Destroy();
        }
        _reflectionAgents.Clear();
        _reflectionCts.Clear();

        // 多 AT：对全部活跃主 agent 执行 stop + 归档 + 销毁
        foreach (var agent in _mainAgents.ToList())
        {
            DestroyAgentTaskCore(agent);
        }
        _mainAgents.Clear();
        _bridges.Clear();
    }

    /// <summary>
    /// 销毁并归档单个主 agent（AT）（R6 右键"销毁并归档" stop 档）：
    /// 全局 stop（同步中止，未完成句柄元数据入自动激活列表）→ 归档快照 → 销毁实例 → 移除集合。
    /// 返回归档 ID（失败返回 null，不阻塞销毁）。
    /// </summary>
    public string? DestroyAgentTask(Guid mainAgentId)
    {
        var agent = _mainAgents.FirstOrDefault(a => a.Id == mainAgentId && !a.IsDestroyed);
        if (agent is null)
            return null;

        var archiveId = DestroyAgentTaskCore(agent);
        _mainAgents.Remove(agent);
        _bridges.Remove(mainAgentId);
        return archiveId;
    }

    /// <summary>单 AT 销毁核心：桥接清理 → 全局 stop → 归档 → 销毁。</summary>
    private string? DestroyAgentTaskCore(Agent agent)
    {
        if (agent.IsDestroyed)
            return null;

        // Q11：先清理桥接全局事件订阅，避免 Destroy 触发的 AgentUnregistered 被旧桥接处理
        if (_bridges.TryGetValue(agent.Id, out var bridge))
            bridge.Cleanup();

        // 全局 stop（同步中止，未完成句柄元数据入自动激活列表）
        try { agent.AgentTask?.StopAll(); }
        catch { /* 中止失败不阻塞归档/销毁 */ }

        // 归档快照
        string? archiveId = null;
        try
        {
            archiveId = agent.Archive?.ArchiveSystem?.Archive(agent, ArchiveReason.ExternalRequest);
        }
        catch { /* 归档失败不阻塞销毁 */ }

        // 销毁
        agent.Destroy();
        return archiveId;
    }

    /// <summary>
    /// 全部立即退出（R8 ③）：遍历所有 AT 全局 stop（同步中止）。各 AT 回空闲后由内核空闲自动归档。
    /// 不销毁实例（"退出"与"销毁并归档"不同——退出仅中止+归档，任务保留可继续对话）。
    /// </summary>
    public void GlobalStopAll()
    {
        foreach (var agent in _mainAgents.ToList())
        {
            if (agent.IsDestroyed)
                continue;
            try { agent.AgentTask?.StopAll(); }
            catch { /* 中止失败不阻塞其他 AT */ }
        }
    }

    /// <summary>
    /// 全部完成后退出（R8 ④）：遍历所有 AT 全局 prestop（异步无损失）。完成后各 AT 回空闲由内核自动归档。
    /// 不销毁实例。兄弟 AT 并发执行。
    /// </summary>
    public async Task GlobalPrestopAll()
    {
        var tasks = _mainAgents
            .Where(a => !a.IsDestroyed && a.AgentTask is not null)
            .Select(a => a.AgentTask!.PrestopAll());
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    // ═══════════════════════════════════════════
    //  反思 agent 管理（提示词优化闭环）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 从任务归档发起反思：ReflectionAgentFactory 生成反思 agent（保留任务上下文 + 最新资产 +
    /// ReflectorRole + 反思模式），注入工具（无主 agent 时），启动流程并投递反思启动信号。
    /// questionPrompt（问题提示文本，可 null）经启动信号注入，帮助反思者聚焦本次反思的主要问题。
    /// 反思 agent 不归档——完成后经 FinishReflection 工具或 UI 中断销毁。
    /// </summary>
    public Agent? StartReflection(string archiveId, string? questionPrompt = null)
    {
        EnsureInitialized();
        if (ArchiveStore is null)
            return null;

        Agent agent;
        try
        {
            agent = ReflectionAgentFactory.Create(archiveId, ArchiveStore, MainAgent);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[OrangeApp] 反思 agent 生成失败: {ex.Message}");
            return null;
        }

        // 无主 agent（从归档列表发起）时由宿主注入工具/AiServiceManager
        if (MainAgent is null)
            InjectRuntimeDependencies(agent);

        _reflectionAgents[agent.Id] = agent;
        StartReflectionFlow(agent, questionPrompt);
        AgentRegistry.RequestTreeRefresh();
        return agent;
    }

    /// <summary>
    /// 结束反思并销毁反思 agent（不归档）。经 ReflectionRuntime.FinishRequested 由 FinishReflection 工具触发，
    /// 或 UI 中断路径调用。
    /// </summary>
    public void StopReflection(Guid agentId)
    {
        if (!_reflectionAgents.Remove(agentId, out var agent))
            return;
        if (_reflectionCts.Remove(agentId, out var cts))
            cts.Cancel();
        if (!agent.IsDestroyed)
            agent.Destroy();
        AgentRegistry.RequestTreeRefresh();
    }

    /// <summary>启动反思 agent 流程（RunFlowSystem）+ 投递反思启动信号驱动反思开始。</summary>
    /// <param name="agent">反思 agent。</param>
    /// <param name="questionPrompt">问题提示文本（可 null）：非空时前置为"用户反馈（本次反思聚焦）"聚焦段。</param>
    private void StartReflectionFlow(Agent agent, string? questionPrompt)
    {
        var cts = new CancellationTokenSource();
        _reflectionCts[agent.Id] = cts;
        // I1：反思 agent 也需 AT（工具执行申请句柄用）；经 AT 托管运行（创建根句柄 + Initialize + RunAsync）
        agent.AgentTask = new AgentTask(agent);
        _ = agent.AgentTask.RunAsync(cts.Token);

        // 反思 agent 刚注册（流程 Idle）可直接接收启动输入——SubmitUserInput 启动窗口暂存，RunAsync 启动后冲洗
        agent.AgentFlow!.SubmitUserInput(BuildReflectionStartPrompt(questionPrompt));
    }

    /// <summary>
    /// 构建反思启动信号文案：聚焦段（问题提示，非空前置）+ 基础流程文案。
    /// 基础文案引用身份提示中的提示词编写原则与 Skill 优化准则（准则定义在 ReflectorRole.PromptText，
    /// 不重复内嵌）；聚焦段仅当 questionPrompt 非空时附加，帮助反思者确定本次反思的主要问题。
    /// </summary>
    private static string BuildReflectionStartPrompt(string? questionPrompt)
    {
        const string basePrompt =
            "反思任务开始：请阅读对话历史了解这次任务的执行情况，审视注入的\u201C反思对象\u201D（原任务 Role 系统提示词最新版）与当前提示词片段。" +
            "按提示词反思者流程优化片段：OpenPromptFragment 打开 → ReplaceInPromptFragment/RewritePromptFragment 编辑 → CommitPromptDraft 提交新版本。" +
            "严格遵循身份提示中的提示词编写原则与 Skill 优化准则（若任务使用了 skill 或聚焦段涉及 skill，按准则健全化/新建 skill）。" +
            "完成后调用 FinishReflection 结束反思。";

        return string.IsNullOrWhiteSpace(questionPrompt)
            ? basePrompt
            : $"## 用户反馈（本次反思聚焦）\n{questionPrompt.Trim()}\n\n{basePrompt}";
    }

    /// <summary>
    /// 激活主 agent 归档（S8/R6/Q12）：Shutdown 旧主 agent -> LoadMainAgent 读档重建 -> 启动新桥接流程。
    /// 树重建信号自动完成（LoadMainAgent -> AgentRegistry.Register -> AgentRegistered -> 新桥接 OnAgentRegistered -> Emit AgentTreeChangedSignal）。
    /// </summary>
    /// <param name="archiveId">归档主 agent 的完整存档 ID。</param>
    /// <param name="bridgeFactory">桥接工厂（VM 注入，复用当前桥接创建方式）。</param>
    /// <param name="ct">取消令牌。</param>
    public Agent ActivateMainAgentArchive(string archiveId, Func<Agent, BridgeModuleBase> bridgeFactory, CancellationToken ct)
    {
        EnsureInitialized();

        // 防重复激活：该 agentId 已有活跃实例（未销毁）时直接返回已有，不再 Load（否则读档重建保留原 Id
        // 会触发 AgentRegistry.Id 冲突异常，且产生重复 AT）。激活/归档两区互斥——已激活的归档不应再被激活。
        if (ArchiveIdFormatter.TryParse(archiveId, out var agentId, out _))
        {
            var existing = _mainAgents.FirstOrDefault(a => a.Id == agentId && !a.IsDestroyed);
            if (existing is not null)
                return existing;
        }

        // 多 AT：激活 = 新增并存（不再 Shutdown 其他 AT）
        var agent = LoadMainAgent(archiveId, bridgeFactory);

        // 启动新桥接流程
        GetBridge(agent.Id)?.Start(ct);
        return agent;
    }

    /// <summary>
    /// 嵌入归档子 agent（grill/归档子agent激活）：读档重建子 agent 嵌入 agent 树原父节点下
    /// （空闲态，不启动 RunAsync、不接收用户输入，仅供阅读上下文）。**不替代主 agent**。
    /// 增量操作：不触碰 MainAgent/Bridge/RunAsync。父侧 SubAgentBackendModule 数据不变
    /// （ChildArchiveId/HasReport 原样保留，可再次保存归档、可再次被父经 LoadAgentArchive 唤醒）。
    /// 递归嵌入父链：目标子 agent 的父（归档态）不在内存时，先递归嵌入父，再嵌入目标。
    /// </summary>
    /// <param name="archiveId">子 agent 完整存档 ID（{agentId}#{version}）。</param>
    /// <returns>嵌入的子 agent（已注册 AgentRegistry）；父不可达时返回 null。</returns>
    public Agent? EmbedChildAgent(string archiveId)
    {
        EnsureInitialized();
        if (ArchiveStore is null)
            return null;

        var visited = new HashSet<string>(StringComparer.Ordinal);
        return EmbedCore(archiveId, visited);
    }

    /// <summary>递归嵌入核心：防环 + 已在内存直接返回 + 父在内存直接嵌入 + 父不在内存递归嵌入父链。</summary>
    private Agent? EmbedCore(string archiveId, HashSet<string> visited)
    {
        if (!visited.Add(archiveId) || visited.Count > 32)
            return null; // 防环/防过深

        // 1. 已在内存（含此前已嵌入）→ 直接返回现有实例，避免重复注册
        if (TryFindRegistered(archiveId) is { } existing)
            return existing;

        // 2. 父在内存 → 直接嵌入
        if (TryEmbed(archiveId) is { } embedded)
            return embedded;

        // 3. 父不在内存 → 读存档取 DelegationModule.parentAgentId → 在内存找父后端拿父存档 ID → 递归嵌入父链
        var parentArchiveId = TryResolveParentArchiveId(archiveId);
        if (parentArchiveId is null)
            return null;

        if (EmbedCore(parentArchiveId, visited) is null)
            return null;

        return TryEmbed(archiveId);
    }

    /// <summary>从存档 ID 解析 Agent.Id 并查 AgentRegistry（已注册则复用，防重复嵌入）。</summary>
    private Agent? TryFindRegistered(string archiveId)
    {
        if (!ArchiveIdFormatter.TryParse(archiveId, out var agentId, out _))
            return null;
        return AgentRegistry.Get(agentId);
    }

    /// <summary>
    /// 按子 agent Id 查询其归档存档 ID（反思目标解析用，IQ2=b 裁定）：
    /// 遍历内存各 agent 的归档管理器句柄元数据，匹配 TargetAgentId==agentId 时返回其 ChildArchiveId（归档后写入句柄元数据）。
    /// 未归档 / 主 agent / 内部委托返回 null。
    /// </summary>
    public string? TryGetChildArchiveId(Guid agentId)
    {
        foreach (var agent in AgentRegistry.GetAll())
        {
            var archiveManager = agent.AgentTask?.ArchiveManager;
            if (archiveManager is null)
                continue;
            var meta = archiveManager.AllMetadata().FirstOrDefault(m => m.TargetAgentId == agentId);
            if (meta is not null)
                return meta.ChildArchiveId;
        }
        return null;
    }

    /// <summary>在归档管理器句柄元数据中找 ChildArchiveId==archiveId 的条目，经其父 agent 的 ArchiveSystem 嵌入读档。</summary>
    private Agent? TryEmbed(string archiveId)
    {
        foreach (var agent in AgentRegistry.GetAll())
        {
            var archiveManager = agent.AgentTask?.ArchiveManager;
            if (archiveManager is null)
                continue;
            var meta = archiveManager.AllMetadata().FirstOrDefault(m => m.ChildArchiveId == archiveId);
            if (meta is not null)
                return agent.Archive?.ArchiveSystem?.LoadForEmbed(archiveId);
        }
        return null;
    }

    /// <summary>
    /// 从存档读 DelegationModule.parentAgentId → 在内存 agent 中找 ChildAgentId 匹配的后端 → 返回其 ChildArchiveId（父存档 ID）。
    /// </summary>
    private string? TryResolveParentArchiveId(string archiveId)
    {
        if (ArchiveStore is null)
            return null;

        var data = ArchiveStore.Load(archiveId);
        if (data is null)
            return null;

        var modules = data.GetArray("modules");
        if (modules is null)
            return null;

        Guid? parentAgentId = null;
        foreach (var item in modules)
        {
            if (item is not JsonObject moduleObj)
                continue;
            if (moduleObj.GetNullableString("typeName") != "DelegationModule")
                continue;
            var moduleData = moduleObj.GetObject("data");
            var parentStr = moduleData?.GetNullableString("parentAgentId");
            if (Guid.TryParse(parentStr, out var id))
            {
                parentAgentId = id;
                break;
            }
        }
        if (parentAgentId is null)
            return null;

        foreach (var agent in AgentRegistry.GetAll())
        {
            var archiveManager = agent.AgentTask?.ArchiveManager;
            if (archiveManager is null)
                continue;
            var meta = archiveManager.AllMetadata().FirstOrDefault(
                m => m.TargetAgentId == parentAgentId.Value && !string.IsNullOrEmpty(m.ChildArchiveId));
            if (meta is not null)
                return meta.ChildArchiveId;
        }
        return null;
    }

    // ═══════════════════════════════════════════
    //  私有辅助
    // ═══════════════════════════════════════════

    private void EnsureInitialized()
    {
        if (!IsInitialized)
            throw new InvalidOperationException("OrangeApp 未初始化，请先调用 Initialize()");
    }

    /// <summary>注册框架级定义（Role/委托/汇报 + 已知模态接口）到全局注册表。</summary>
    private static void RegisterFrameworkDefinitions(string amsRoot)
    {
        // 全部内置定义（Role/委托/汇报）统一经 BuiltInDefinitions.RegisterAll() 注册
        BuiltInDefinitions.RegisterAll();

        // 硬编码注册 MCP Server（当前阶段：Godot MCP on HTTP 9080）
        McpServerRegistry.Register(new McpServerConfig
        {
            ServerId = "godot",
            Name = "Godot MCP",
            Transport = McpTransport.Http,
            Url = "http://localhost:9080/mcp"
        });

        // screen-ops MCP Server（stdio，.NET 进程自动启动）
        // InternalTools=true：原子操作不注册到 ToolRegistry、不对 LLM 可见
        // LLM 只能通过 ExecuteActions/TakeScreenshot 编排调用，确保截图自动嵌入
        // 布局假设（路径边界裁定 2026-08-09 QI6-b）：amsRoot 隐含 Ams 仓库根，
        // 即 mcp-servers 工程位于 {amsRootDirectory}/mcp-servers/ 下。改动 amsRootDirectory 到非仓库目录时此 MCP 会失效。
        var screenOpsProjectPath = Path.Combine(amsRoot, "mcp-servers", "screen-ops", "ScreenOpsServer.csproj");
        McpServerRegistry.Register(new McpServerConfig
        {
            ServerId = "screen-ops",
            Name = "屏幕操作 MCP",
            Transport = McpTransport.Stdio,
            Command = "dotnet",
            Arguments = new[] { "run", "--project", screenOpsProjectPath },
            InternalTools = true
        });

        // MIGRATION: 内部委托类型已死代码化
        // BuiltInInternalDelegations.Register();
    }

    /// <summary>注册机制必需工具（DelegationTools/InternalDelegationTriggerTools）到 FrameworkToolRegistry + ToolPackageRegistry：
    /// 执行逻辑 + 元数据 + 层2绑定，无条件注册（不随版本声明）。包管理注册链（S3）：注册内置包标签 → 扫描双产出 → 按包 RegisterPackage → BindExecutable。</summary>
    private static void RegisterEngineEssentialTools()
    {
        // 内置包标签默认注册（默认标签 = 包名，I5；ADR 0041 细粒度包拆分，含机制必需包）
        FrameworkTagRegistry.RegisterTags(
            EngineToolCatalog.Packages.Keys.Concat(new[] { "delegation", "internal-delegation", "reflection" }));

        var collected = new List<ToolMetadata>();
        var scanner = new ToolReflectionScanner(
            FrameworkToolRegistry.Register,
            registerMetadata: m => collected.Add(m));
        scanner.ScanType(typeof(DelegationTools));
        scanner.ScanType(typeof(InternalDelegationTriggerTools));
        scanner.ScanType(typeof(ReflectionTools));
        scanner.ScanType(typeof(SkillReflectionTools));

        RegisterToolMetadataAndBind(collected);
    }

    /// <summary>注册全部业务工具层1元数据（ToolPackageRegistry basis/ams 包，可查询不可执行）。
    /// 执行逻辑由 <see cref="ToolBindingService"/> 按启用包声明绑定。</summary>
    private static void RegisterBusinessToolMetadata()
    {
        var collected = new List<ToolMetadata>();
        var scanner = new ToolReflectionScanner(
            _ => { },
            registerMetadata: m => collected.Add(m));
        foreach (var type in EngineToolCatalog.GetAllClasses())
        {
            // 项目模式关闭时跳过工作区文档编辑工具元数据（非项目模式不注册）
            if (!ToolBindingService.ProjectModeEnabled && type == typeof(Orange.Ams.Tools.BuiltIn.WorkspaceDocTools))
                continue;
            scanner.ScanType(type);
        }

        foreach (var group in collected.GroupBy(m => m.Package))
        {
            if (ToolPackageRegistry.IsPackageRegistered(group.Key))
            {
                foreach (var metadata in group)
                    ToolPackageRegistry.AddToolToPackage(group.Key, metadata);
            }
            else
            {
                ToolPackageRegistry.RegisterPackage(group.Key, new[] { group.Key }, group);
            }
        }
    }

    /// <summary>按包注册元数据（包不存在 RegisterPackage 创建，已存在 AddToolToPackage 追加）并绑定既有执行逻辑。</summary>
    private static void RegisterToolMetadataAndBind(IReadOnlyList<ToolMetadata> collected)
    {
        foreach (var group in collected.GroupBy(m => m.Package))
        {
            if (ToolPackageRegistry.IsPackageRegistered(group.Key))
            {
                foreach (var metadata in group)
                    ToolPackageRegistry.AddToolToPackage(group.Key, metadata);
            }
            else
            {
                ToolPackageRegistry.RegisterPackage(group.Key, new[] { group.Key }, group);
            }
            foreach (var metadata in group)
            {
                if (FrameworkToolRegistry.Get(metadata.FullName) is { } fn)
                    ToolPackageRegistry.BindExecutable(metadata.FullName, fn);
            }
        }
    }

    /// <summary>
    /// 资产重载后重新绑定工具（part6 阶段 1，订阅 AssetsReloaded）：
    /// 业务工具按新 EnabledToolPackages 重建（引擎包 + 动态包），机制必需工具保留。
    /// 已创建 agent 不受影响（工具池在创建时快照）；新 agent 用新绑定。
    /// </summary>
    private void RebindTools()
    {
        // m-11：Rebind 异常不从中断 AssetsReloaded 订阅链 / 从 Reload 逃逸——记录并继续
        try
        {
            var warnings = new List<string>();
            ToolBindingService.Rebind(Assets.EnabledToolPackages, warnings);
            foreach (var warning in warnings)
                Console.Error.WriteLine($"[OrangeApp] 工具绑定警告: {warning}");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[OrangeApp] 工具绑定失败（已捕获，不阻断资产重载）: {ex.Message}");
        }
    }

    /// <summary>读档后注入 AiServiceManager + 从全局注册表全量拉取框架工具到重建的 Agent。</summary>
    private void InjectRuntimeDependencies(Agent agent)
    {
        // 注入 AiServiceManager
        agent.AiService!.Manager = AiServiceManager!;

        // 从全局注册表全量拉取框架级全局静态工具（不做白名单过滤，可见性由可见性机制检查）
        agent.ToolRegistry!.LoadFrameworkTools();
    }

    /// <summary>
    /// 旧管理者归档一次性迁移（S7c，2026-08-24，7-4=b 裁定）——把 .ams/managers/ 迁移到常规归档 .ams/archives/
    /// （剥离 isManager 标记）。迁移完成后重命名源目录为 .migrated（幂等标记，保留源数据防误删）。
    /// 迁移完成后由后续 LoadOrRebuildArchiveIndex 扫描重建 index.json，旧管理者归档可经 ListMainAgents 列出、激活复用。
    /// 迁移失败不阻塞启动（保留源目录供下次重试）。
    /// </summary>
    private void MigrateLegacyManagers()
    {
        if (ArchiveStore is not FileSystemArchiveStore fs)
            return; // 非文件系统存储无旧管理者目录

        // 路径与存档后端同源（review 修复：旧 .ams/managers 与 .ams/archives 均位于 fs.BaseDirectory 的父目录 .ams 下，
        // 不能硬编码 workspaceRoot，否则自定义 archiveStorePath 时迁移成果不可见）
        var amsDir = Path.GetDirectoryName(fs.BaseDirectory)!;
        var managersRoot = Path.Combine(amsDir, "managers");
        if (!Directory.Exists(managersRoot))
            return;

        try
        {
            var archivesRoot = fs.BaseDirectory;
            Directory.CreateDirectory(archivesRoot);

            // 只迁移 Guid 命名的管理者子目录内的 JSON（保留相对路径；跳过顶层散文件如 managers-index.json，避免游离文件，N4 修复）
            foreach (var mgrDir in Directory.EnumerateDirectories(managersRoot))
            {
                if (!Guid.TryParse(Path.GetFileName(mgrDir), out _))
                    continue;

                foreach (var file in Directory.EnumerateFiles(mgrDir, "*.json", SearchOption.AllDirectories))
                {
                    var relPath = Path.GetRelativePath(managersRoot, file);
                    var json = File.ReadAllText(file);
                    var node = JsonNode.Parse(json)?.AsObject();
                    if (node is null)
                    {
                        // 损坏 JSON 跳过并警告（N5 修复：不静默写回含 isManager 的未剥离内容；数据保留在源目录 .migrated）
                        Console.Error.WriteLine($"[OrangeApp] 旧管理者归档迁移：跳过损坏 JSON（{relPath}），数据保留待人工处理");
                        continue;
                    }
                    node.Remove("isManager"); // 剥离 isManager 标记（常规归档无此标记）

                    var dstPath = Path.Combine(archivesRoot, relPath);
                    if (File.Exists(dstPath))
                        continue; // GUID/版本冲突：跳过不覆盖
                    Directory.CreateDirectory(Path.GetDirectoryName(dstPath)!);
                    File.WriteAllText(dstPath, node.ToJsonString());
                }
            }

            // 迁移完成：重命名源目录（幂等标记；不删除，防未迁移条目数据丢失）。
            // 若 .migrated 已存在（上次半途失败/人工残留），视为已迁移，清理源目录残留即可。
            var migratedPath = managersRoot + ".migrated";
            if (Directory.Exists(migratedPath))
            {
                Directory.Delete(managersRoot, recursive: true);
                return;
            }
            Directory.Move(managersRoot, migratedPath);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[OrangeApp] 旧管理者归档迁移失败（不阻塞启动，下次重试）: {ex.Message}");
        }
    }

    /// <summary>
    /// 主 agent 间委托通道能力统一注册（S1，2026-08-24）：空壳多委托容器 + 主 agent grill 模块 + 常驻工具经 Role 运行时扩展白名单注入。
    /// CreateMainAgent / LoadMainAgent 共用。
    /// </summary>
    private static void RegisterMainAgentDelegationCapabilities(Agent agent)
    {
        // 空壳多委托容器（主 agent 接受委托的槽容器）。
        // 读档场景：DelegationModule 已由 ArchiveSystem.DeserializeModules 反射重建（含贡献者注册），跳过；新建场景：注册空壳。
        if (agent.GetModule<DelegationModule>() is null)
        {
            var delegation = new DelegationModule();
            delegation.Register(agent);
            agent.ContextManager!.RegisterContributor(delegation);
            agent.ToolRegistry!.RegisterVisibilityContributor(delegation);
        }

        // 主 agent 间委托的 grill 编排模块
        if (agent.GetModule<MainAgentGrillModule>() is null)
        {
            var grill = new MainAgentGrillModule();
            grill.Register(agent);
        }

        // AT 标题模块（S6）
        if (agent.GetModule<AtTitleModule>() is null)
        {
            var titleModule = new AtTitleModule();
            titleModule.Register(agent);
        }

        // 常驻工具经 Role 运行时扩展白名单注入（可见性 I1-c；工具本体于 S2/S6 注册，此处仅注入名）
        agent.Role!.ExtraAllowedToolNames.Add("delegation_ListMainAgents");
        agent.Role!.ExtraAllowedToolNames.Add("delegation_SetAtTitle");

        // doc-write 文档写入工具可见性（主 agent 专用；贡献者独立于 Role 切换，阶段切换天然保持）
        agent.ToolRegistry!.RegisterVisibilityContributor(new DocWriteVisibilityContributor());
    }
}
