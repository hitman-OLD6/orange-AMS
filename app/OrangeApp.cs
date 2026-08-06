namespace Orange.Ams.App;

using Orange.Ams;
using Orange.Ams.AiService;
using Orange.Ams.Assets;
using Orange.Ams.Bridges;
using Orange.Ams.Config;
using Orange.Ams.Definitions.BuiltIn;
using Orange.Ams.Mcp;
using Orange.Ams.Serialization;
using Orange.Ams.Skills;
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

    /// <summary>AI 服务管理器。</summary>
    public AiServiceManager? AiServiceManager { get; private set; }

    /// <summary>存档存储后端。</summary>
    public IArchiveStore? ArchiveStore { get; private set; }

    /// <summary>主 Agent（未绑定时 null）。</summary>
    public Agent? MainAgent { get; private set; }

    /// <summary>桥接模块（未挂载时 null）。类型为内核抽象，容纳 Console/Avalonia 等异构桥接（Q6 决策）。</summary>
    public BridgeModuleBase? Bridge { get; private set; }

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
        AiServiceManager = new AiServiceManager();
        AiServiceManager.LoadFromDirectory(amsRoot);

        // 4. 从配置取 archive store 路径 → 创建 IArchiveStore
        //    归档与工作区绑定：未配置 archiveStorePath 时复用 workspaceRoot，
        //    并回写 Config.ArchiveStorePath 使属性反映实际使用值。
        var workspaceRoot = Environment.ResolveWorkspaceRoot(Config.WorkspaceRoot);
        var archivePath = string.IsNullOrEmpty(Config.ArchiveStorePath)
            ? workspaceRoot
            : Config.ArchiveStorePath;
        Config.ArchiveStorePath = archivePath;
        ArchiveStore = new FileSystemArchiveStore(archivePath);

        // 确保工作区根目录存在四个工作区文档空白模板（USER/PROJECT/COMMUNICATION/RULE.md）
        Environment.EnsureWorkspaceDocTemplates(workspaceRoot);

        // 5. 注册框架级定义（Role/委托类型）到注册表
        RegisterFrameworkDefinitions(amsRoot);

        // 5.1 资产管理器初始化（扫描版本 + 资产包注册表 + 加载；内置定义经 ReplaceAll 重建，外部资产覆盖）
        Assets.Initialize(new AssetManagerOptions
        {
            WorkspaceRoot = workspaceRoot,
            ActiveVersion = Config.ActiveVersion,
            StrictAssetMode = Config.StrictAssetMode,
            AssetRegistryPath = Config.AssetRegistryPath,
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

        IsInitialized = true;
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

        if (MainAgent is not null)
            throw new InvalidOperationException("主 Agent 已存在，请先 Shutdown");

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
            agent.ToolRegistry!.RegisterVisibilityContributor(phaseMgmt);
        }

        // 工具：从全局注册表全量拉取框架级全局静态工具
        agent.ToolRegistry!.LoadFrameworkTools();

        // 挂载桥接（工厂注入，agent 已创建后挂载，CreateSystems 需 agent 上下文）
        var bridge = bridgeFactory(agent);
        agent.RegisterBridgeModule(bridge);
        Bridge = bridge;

        MainAgent = agent;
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

        if (MainAgent is not null)
            throw new InvalidOperationException("主 Agent 已存在，请先 Shutdown");

        ArgumentNullException.ThrowIfNull(bridgeFactory);

        var agent = AgentBuilder.Load(archiveId, ArchiveStore!);
        agent.IsMainAgent = true;

        // 注入工具 + AiServiceManager（读档后注入）
        InjectRuntimeDependencies(agent);

        // 挂载桥接（工厂注入，读档重建后挂载）
        var bridge = bridgeFactory(agent);
        agent.RegisterBridgeModule(bridge);
        Bridge = bridge;

        MainAgent = agent;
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

    /// <summary>GlobalConfigManager.Reload() + 遍历所有活跃 agent 调 ConfigSystem.Reload()。</summary>
    public void ReloadConfig()
    {
        EnsureInitialized();
        GlobalConfigManager.Reload();

        // 重新填充 app 级配置
        GlobalConfigManager.GetConfig(OrangeAppConfig.ConfigModuleTypeId, Config);

        // 遍历所有活跃 agent（含主 agent + 委托创建的子 agent）调 ConfigSystem.Reload()
        foreach (var agent in AgentRegistry.GetAll())
        {
            if (!agent.IsDestroyed)
            {
                agent.Config?.ConfigSystem?.Reload();
            }
        }
    }

    /// <summary>替换桥接模块。</summary>
    public void ReplaceBridge(BridgeModuleBase newBridge)
    {
        ArgumentNullException.ThrowIfNull(newBridge);
        EnsureInitialized();
        if (MainAgent is null)
            throw new InvalidOperationException("主 Agent 未绑定");

        // 注销旧桥接（如果有）
        if (Bridge is not null)
        {
            MainAgent.RemoveModule(Bridge);
            Bridge = null;
        }

        MainAgent.RegisterBridgeModule(newBridge);
        Bridge = newBridge;
    }

    /// <summary>销毁主 Agent + 清理资源。Q11/S8：先清理桥接（取消全局事件订阅），再销毁 agent。</summary>
    public void Shutdown()
    {
        // Q11：先清理桥接全局事件订阅，避免 Destroy 触发的 AgentUnregistered 被旧桥接处理
        Bridge?.Cleanup();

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

        if (MainAgent is { IsDestroyed: false } agent)
        {
            agent.Destroy();
        }
        MainAgent = null;
        Bridge = null;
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
        _ = Task.Run(() => agent.AgentFlow!.FlowSystem!.RunAsync(cts.Token));

        // PostSignal 绕过 IsFlowIdle 守卫——反思 agent 刚注册（流程 Idle）可直接接收启动信号
        agent.AgentFlow!.PostSignal(new UserInputSignal(BuildReflectionStartPrompt(questionPrompt)));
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
    public void ActivateMainAgentArchive(string archiveId, Func<Agent, BridgeModuleBase> bridgeFactory, CancellationToken ct)
    {
        EnsureInitialized();

        // 1. Shutdown 旧主 agent（含 Bridge.Cleanup + agent.Destroy）
        Shutdown();

        // 2. LoadMainAgent 读档重建（含递归读档子 agent + RestoreFlowState + 挂载新桥接）
        var agent = LoadMainAgent(archiveId, bridgeFactory);

        // 3. 启动新桥接流程
        Bridge!.Start(ct);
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
        // 内置包标签默认注册（默认标签 = 包名，I5）
        FrameworkTagRegistry.RegisterTags(new[] { "basis", "ams" });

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
}
