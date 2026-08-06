using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Mcp;
using Orange.Ams.Modules;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams.Systems;

/// <summary>
/// 归档机制——附着于 ArchiveModule，实现存档/读档/唤醒（ADR 0025）。
/// Archive：递归归档活跃子 agent → 序列化所有 IArchiveSerializable 模块 → 存档（不销毁，由调用方 Destroy）。
/// Load：从存档重建 Agent（反射创建模块空壳 → Deserialize → 重建普通模块 → 递归读档运行时中断子 agent）。
/// Reactivate：Load 重建子 agent + replace/inject 委托内容，唤醒后续由 RestoreDelegationAsync 接管。
/// </summary>
public sealed class ArchiveSystem : SystemBase
{
    /// <summary>普通模块类型注册表（typeName → Type），供读档反射创建空壳。</summary>
    private static readonly Dictionary<string, Type> OrdinaryModuleTypes = new()
    {
        [nameof(DelegationModule)] = typeof(DelegationModule),
        [nameof(FileWindowModule)] = typeof(FileWindowModule),
        [nameof(TaskConfigModule)] = typeof(TaskConfigModule),
        [nameof(AnswerModule)] = typeof(AnswerModule),
        [nameof(DocManagerModule)] = typeof(DocManagerModule),
        [nameof(GrillDelegationModule)] = typeof(GrillDelegationModule),
        [nameof(InquiryModule)] = typeof(InquiryModule),
        [nameof(InquiryProjectionModule)] = typeof(InquiryProjectionModule),
        // 委托后端重构新增（S5/S8）
        [nameof(SubAgentBackendModule)] = typeof(SubAgentBackendModule),
        // 内部委托后端重构新增
        [nameof(InternalDelegationBackendModule)] = typeof(InternalDelegationBackendModule),
        [nameof(InternalDelegationContextModule)] = typeof(InternalDelegationContextModule),
        // 压缩模块（S12，按需注册，归档时若已注册则参与 WriteArchive/ReadArchive）
        [nameof(CompressionModule)] = typeof(CompressionModule),
        // 常驻普通模块（Agent 构造时自动注册，读档时需恢复）
        [nameof(HardInfoTableModule)] = typeof(HardInfoTableModule),
        [nameof(RecordPostProcessModule)] = typeof(RecordPostProcessModule),
        // 读档恢复补全：以下模块归档时存在但读档时被静默跳过
        [nameof(GrillBackendModule)] = typeof(GrillBackendModule),
        [nameof(PhasedPlanningBackendModule)] = typeof(PhasedPlanningBackendModule),
        [nameof(PhaseManagementModule)] = typeof(PhaseManagementModule),
        [nameof(PlanDocumentModule)] = typeof(PlanDocumentModule),
        [nameof(McpConnectionModule)] = typeof(McpConnectionModule),
        [nameof(ContextPromptModule)] = typeof(ContextPromptModule),
        // 动态提示词模块（按需经委托 hook 注册，读档时恢复脚本路径，编译惰性）
        [nameof(DynamicPromptModule)] = typeof(DynamicPromptModule),
    };

    /// <summary>核心/框架模块类型名集合（读档时从已注册实例找，不反射创建）。</summary>
    private static readonly HashSet<string> CoreFrameworkModuleNames = new()
    {
        nameof(ConfigModule), nameof(RoleModule), nameof(InstructionModule),
        nameof(ContextManagerModule), nameof(ConversationModule), nameof(AiServiceModule),
        nameof(ToolRegistryModule), nameof(DelegationHandlerModule),
        nameof(ArchiveModule),
        nameof(AgentFlowModule),
    };

    private IArchiveStore Store => ((ArchiveModule)Host).Store;

    public ArchiveSystem(ArchiveModule host, Agent owner) : base(host, owner) { }

    // ═══════════════════════════════════════════
    //  Archive
    // ═══════════════════════════════════════════

    /// <summary>
    /// 归档 Agent。递归归档活跃子 agent → 序列化模块 → 存档。
    /// 不调 Destroy（由调用方在 Archive 返回后显式调用）。
    /// </summary>
    /// <returns>完整存档 ID（{agentId}#{version}）。</returns>
    public string Archive(Agent agent, ArchiveReason reason, string relativePath = "")
    {
        ArgumentNullException.ThrowIfNull(agent);
        var isAuto = reason == ArchiveReason.AutoSave;

        // 1. 递归归档活跃子 agent（遍历 DelegationBackendModule 触发后端 System.Archive()）
        // S1 修复：不再因 ChildArchiveId 已设置而 skip--以内存最新状态为准，全部覆写归档。
        // 不在内存中的子 agent（已销毁）由 SubAgentBackendSystem.Archive() 的 null/destroyed 守卫跳过。
        // 用 AllModules.OfType 因 GetModules<T> 精确匹配不返回子类（SubAgentBackendModule/InternalDelegationBackendModule）
        foreach (var backendModule in agent.AllModules.OfType<DelegationBackendModule>())
        {
            // S2：计算子 agent 的 relativePath 并设置到模块上，供后端 System.Archive() 读取
            var childAgentId = GetChildAgentId(backendModule);
            if (childAgentId != Guid.Empty)
            {
                backendModule.ArchiveRelativePath = string.IsNullOrEmpty(relativePath)
                    ? $"{agent.Id}/children/{childAgentId}"
                    : $"{relativePath}/children/{childAgentId}";
            }
            else
            {
                backendModule.ArchiveRelativePath = null;
            }

            // 自动存档时子 agent 归档原因同样用 AutoSave（override 模式，BackendSystem 优先读取）
            if (isAuto)
                backendModule.ArchiveReasonOverride = ArchiveReason.AutoSave;

            backendModule.BackendSystem?.Archive();
            backendModule.ArchiveRelativePath = null; // 重置
            backendModule.ArchiveReasonOverride = null; // 重置
        }


        // 2. 生成新版本号
        var version = Store.GetLatestVersion(agent.Id, relativePath) + 1;

        // 3. 序列化所有 IArchiveSerializable 模块
        var modulesArray = new JsonArray();
        foreach (var module in agent.AllModules)
        {
            if (module is IArchiveSerializable serializable)
            {
                modulesArray.Add(new JsonObject
                {
                    ["typeName"] = module.GetType().Name,
                    ["data"] = serializable.Serialize(),
                });
            }
        }

        // 4. 组装存档数据
        var archiveId = ArchiveIdFormatter.Format(agent.Id, version);
        var timestamp = DateTimeOffset.UtcNow;
        var data = new JsonObject
        {
            ["archiveId"] = archiveId,
            ["agentId"] = agent.Id.ToString(),
            ["archiveReason"] = reason.ToString(),
            ["timestamp"] = timestamp.ToString("O"),
            ["version"] = version,
            ["modules"] = modulesArray,
        };

        // 5. 存档
        Store.Save(agent.Id, version, data, relativePath);

        // 6. 主 agent 归档后构建 meta.json + 更新 index.json
        if (IsMainAgent(agent))
        {
            BuildAndSaveMeta(agent, archiveId);
            UpdateIndex(agent, archiveId, timestamp, isAuto);
        }

        return archiveId;
    }

    // ═══════════════════════════════════════════
    //  AutoSave 滚动清理
    // ═══════════════════════════════════════════

    /// <summary>
    /// 滚动清理整棵主 agent 树的自动存档（AutoSave 版本）：每个 agent（主 + 子）最多保留最新 3 个 AutoSave 版本。
    /// 手动保存（ExternalRequest 等非 AutoSave）版本不受影响。删除的均为非最新版本，index/meta 的 LatestArchiveId 不受影响。
    /// </summary>
    public void TrimAutoVersionsForTree()
    {
        // 主 agent 自身（relativePath 空 = {mainAgentId} 目录）
        TrimAutoVersions(Owner.Id, "");

        // 子 agent：沿 meta.json 树结构定位（meta.RelativePath 不含主 agentId 前缀，需拼接）
        var mainAgentId = Owner.Id;
        var meta = Store.LoadMeta(mainAgentId);
        if (meta is null)
            return;
        TrimAutoVersionsInMeta(meta.Children, mainAgentId);
    }

    private void TrimAutoVersionsInMeta(List<MetaChildEntry> children, Guid mainAgentId)
    {
        foreach (var child in children)
        {
            // store relativePath = "{mainAgentId}/{meta.RelativePath}"
            var storePath = string.IsNullOrEmpty(child.RelativePath)
                ? mainAgentId.ToString()
                : $"{mainAgentId}/{child.RelativePath}";
            TrimAutoVersions(child.AgentId, storePath);
            TrimAutoVersionsInMeta(child.Children, mainAgentId);
        }
    }

    /// <summary>清理单个 agent 的 AutoSave 版本：扫描所有存档读顶层 archiveReason，保留最新 3 个 AutoSave，删除更旧的。</summary>
    private void TrimAutoVersions(Guid agentId, string relativePath)
    {
        var versions = Store.GetVersions(agentId, relativePath);
        if (versions.Count == 0)
            return;

        // 扫描每个存档顶层 archiveReason 收集 AutoSave 版本（GetVersions 已升序）
        var autoVersions = new List<int>();
        foreach (var version in versions)
        {
            var data = Store.Load(ArchiveIdFormatter.Format(agentId, version));
            var reason = data?.GetNullableString("archiveReason");
            if (reason == ArchiveReason.AutoSave.ToString())
                autoVersions.Add(version);
        }

        // autoVersions 升序：删除最旧的（头部），保留最新 3 个
        var excess = autoVersions.Count - 3;
        for (int i = 0; i < excess; i++)
        {
            Store.Delete(agentId, autoVersions[i], relativePath);
        }
    }

    /// <summary>判断 agent 是否为主 agent（无 DelegationModule 或 ParentAgentId 为空）。</summary>
    private static bool IsMainAgent(Agent agent)
    {
        var delModule = agent.GetModule<DelegationModule>();
        return delModule is null || delModule.ParentAgentId == Guid.Empty;
    }

    /// <summary>从后端模块获取子 agent ID。</summary>
    private static Guid GetChildAgentId(DelegationBackendModule backendModule)
    {
        if (backendModule is SubAgentBackendModule subModule)
            return subModule.ChildAgentId;
        if (backendModule is PhasedPlanningBackendModule phaseModule)
            return phaseModule.ChildAgentId;
        return Guid.Empty;
    }

    /// <summary>构建并保存 meta.json。</summary>
    private void BuildAndSaveMeta(Agent mainAgent, string mainArchiveId)
    {
        var meta = new ArchiveMeta
        {
            MainAgentId = mainAgent.Id,
            LatestArchiveId = mainArchiveId,
            Children = BuildMetaChildren(mainAgent, ""),
        };
        Store.SaveMeta(mainAgent.Id, meta);
    }

    /// <summary>递归构建子 agent 树的 MetaChildEntry 列表。</summary>
    private List<MetaChildEntry> BuildMetaChildren(Agent parent, string parentRelativePath)
    {
        var children = new List<MetaChildEntry>();
        foreach (var backendModule in parent.AllModules.OfType<DelegationBackendModule>())
        {
            var childAgentId = GetChildAgentId(backendModule);
            if (childAgentId == Guid.Empty)
                continue;

            var childRelativePath = string.IsNullOrEmpty(parentRelativePath)
                ? $"children/{childAgentId}"
                : $"{parentRelativePath}/children/{childAgentId}";

            var childArchiveId = backendModule.ChildArchiveId ?? "";

            List<MetaChildEntry> grandChildren;
            var childAgent = AgentRegistry.Get(childAgentId);
            if (childAgent is not null && !childAgent.IsDestroyed)
            {
                grandChildren = BuildMetaChildren(childAgent, childRelativePath);
            }
            else
            {
                grandChildren = ReadOldMetaChildren(parent, childAgentId);
            }

            children.Add(new MetaChildEntry
            {
                AgentId = childAgentId,
                RelativePath = childRelativePath,
                LatestArchiveId = childArchiveId,
                Children = grandChildren,
            });
        }
        return children;
    }

    /// <summary>从旧 meta.json 读取指定子 agent 的后代列表。</summary>
    private List<MetaChildEntry> ReadOldMetaChildren(Agent parent, Guid childAgentId)
    {
        var mainAgentId = IsMainAgent(parent) ? parent.Id : parent.GetModule<DelegationModule>()!.ParentAgentId;
        var oldMeta = Store.LoadMeta(mainAgentId);
        if (oldMeta is null)
            return new List<MetaChildEntry>();
        return FindMetaChildren(oldMeta.Children, childAgentId);
    }

    /// <summary>递归查找 meta 树中指定 agentId 的 Children 列表。</summary>
    private static List<MetaChildEntry> FindMetaChildren(List<MetaChildEntry> entries, Guid agentId)
    {
        foreach (var entry in entries)
        {
            if (entry.AgentId == agentId)
                return entry.Children;
            var found = FindMetaChildren(entry.Children, agentId);
            if (found.Count > 0)
                return found;
        }
        return new List<MetaChildEntry>();
    }

    /// <summary>更新 index.json（新增或更新主 agent 条目）。</summary>
    private void UpdateIndex(Agent mainAgent, string archiveId, DateTimeOffset timestamp, bool isAuto)
    {
        var index = Store.LoadIndex() ?? new ArchiveIndex();
        var roleId = mainAgent.Role?.RoleId ?? "Unknown";
        var displayName = $"{roleId} ({mainAgent.Id.ToString("N")[..8]})";

        var childAgentIds = new List<Guid>();
        foreach (var backendModule in mainAgent.AllModules.OfType<DelegationBackendModule>())
        {
            var childId = GetChildAgentId(backendModule);
            if (childId != Guid.Empty)
                childAgentIds.Add(childId);
        }

        var existing = index.MainAgents.FirstOrDefault(e => e.AgentId == mainAgent.Id);
        if (existing is not null)
        {
            existing.DisplayName = displayName;
            existing.AgentType = roleId;
            existing.LastArchivedAt = timestamp;
            existing.LatestArchiveId = archiveId;
            existing.ChildAgentIds = childAgentIds;
            existing.IsAuto = isAuto;
        }
        else
        {
            index.MainAgents.Add(new MainAgentEntry
            {
                AgentId = mainAgent.Id,
                DisplayName = displayName,
                AgentType = roleId,
                CreatedAt = timestamp,
                LastArchivedAt = timestamp,
                LatestArchiveId = archiveId,
                ChildAgentIds = childAgentIds,
                IsAuto = isAuto,
            });
        }
        Store.SaveIndex(index);
    }

    // ═══════════════════════════════════════════
    //  Load
    // ═══════════════════════════════════════════

    /// <summary>
    /// 从存档创建孤儿 agent（查看读档，不激活生命周期）。供宿主程序使用（无需 agent 实例）。
    /// </summary>
    public static Agent CreateOrphanAgent(IArchiveStore store, string archiveId)
    {
        var data = store.Load(archiveId)
            ?? throw new InvalidOperationException($"存档 '{archiveId}' 不存在");
        return BuildAgentFromArchive(store, data, toolSourceAgent: null, skipRestore: true, skipRegistry: true);
    }

    /// <summary>
    /// 归档孤儿 agent 到存档（查看模式下编辑后写回）。供宿主程序使用。
    /// </summary>
    public static string ArchiveOrphan(IArchiveStore store, Agent orphan, string originalArchiveId, ArchiveReason reason)
    {
        // 解析原 archiveId 获取 agentId 用于版本号计算
        if (!ArchiveIdFormatter.TryParse(originalArchiveId, out var agentId, out _))
            agentId = orphan.Id;

        // 生成新版本号
        var version = store.GetLatestVersion(agentId) + 1;

        // 序列化所有模块
        var modulesArray = new JsonArray();
        foreach (var module in orphan.AllModules)
        {
            if (module is IArchiveSerializable serializable)
            {
                modulesArray.Add(new JsonObject
                {
                    ["typeName"] = module.GetType().Name,
                    ["data"] = serializable.Serialize(),
                });
            }
        }

        var archiveId = ArchiveIdFormatter.Format(agentId, version);
        var data = new JsonObject
        {
            ["archiveId"] = archiveId,
            ["agentId"] = agentId.ToString(),
            ["archiveReason"] = reason.ToString(),
            ["timestamp"] = DateTimeOffset.UtcNow.ToString("O"),
            ["version"] = version,
            ["modules"] = modulesArray,
        };

        store.Save(agentId, version, data);
        return archiveId;
    }

    /// <summary>
    /// 从存档重建 Agent（含子树）。
    /// toolSourceAgent 提供工具池 + AiServiceManager（子 agent 读档时由父注入；顶层读档为 null，由宿主注入）。
    /// </summary>
    public Agent Load(string archiveId)
    {
        var data = Store.Load(archiveId)
            ?? throw new InvalidOperationException($"存档 '{archiveId}' 不存在");
        return BuildAgentFromArchive(Store, data, toolSourceAgent: Owner);
    }

    /// <summary>
    /// 查看看档--从存档重建孤儿 Agent（不激活生命周期）。
    /// 与 <see cref="Load"/> 的区别：
    /// - skipRestore=true：不调 RestoreFlowState（无 pending 工具重试/委托恢复 fire-and-forget）。
    /// - skipRegistry=true：不注册到 AgentRegistry（孤儿 agent 由归档查看器管理生命周期）。
    /// - toolSourceAgent=null：不注入工具/AiServiceManager（查看模式不执行工具）。
    /// - 不递归读档子 agent（RestoreFlowState 跳过，委托恢复分支不触发）。
    /// 返回的孤儿 agent 的 ConversationModule.Entries 可读（对话记录可展示）。
    /// </summary>
    /// <param name="archiveId">完整存档 ID（{agentId}#{version}）。</param>
    /// <returns>孤儿 agent 实例（不在 AgentRegistry，不接入正式运行）。</returns>
    public Agent LoadForView(string archiveId)
    {
        var data = Store.Load(archiveId)
            ?? throw new InvalidOperationException($"存档 '{archiveId}' 不存在");
        return BuildAgentFromArchive(Store, data, toolSourceAgent: null, skipRestore: true, skipRegistry: true);
    }

    /// <summary>
    /// 从存档数据重建 Agent（静态，供 AgentBuilder.Load 顶层入口 + 递归读档共用）。
    /// </summary>
    /// <param name="store">存档存储后端。</param>
    /// <param name="archiveData">存档 JsonObject。</param>
    /// <param name="toolSourceAgent">工具/AiServiceManager 来源 Agent（子 agent 读档时为父；顶层为 null）。</param>
    /// <param name="skipRestore">是否跳过 RestoreFlowState（查看看档用，默认 false）。</param>
    /// <param name="skipRegistry">是否跳过 AgentRegistry 注册（孤儿 agent 用，默认 false）。</param>
    internal static Agent BuildAgentFromArchive(IArchiveStore store, JsonObject archiveData, Agent? toolSourceAgent, bool skipRestore = false, bool skipRegistry = false)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(archiveData);

        // 1. 读取元数据
        var agentId = Guid.Parse(archiveData["agentId"]!.GetValue<string>());
        var modulesArray = archiveData.GetArray("modules")
            ?? throw new InvalidOperationException("存档 modules 字段缺失或非数组");

        // 2. 创建 10 个核心/框架模块空壳
        var config = new ConfigModule();
        var role = new RoleModule();
        var instruction = new InstructionModule();
        var contextManager = new ContextManagerModule();
        var conversation = new ConversationModule();
        var aiService = new AiServiceModule();
        var toolRegistry = new ToolRegistryModule();
        var delegationHandler = new DelegationHandlerModule();
        var archive = new ArchiveModule { Store = store };
        var agentFlow = new AgentFlowModule();

        // 3. 组装 AgentOptions + 创建 Agent（读档模式）
        var options = new AgentOptions(
            config, role, instruction, contextManager, conversation,
            aiService, toolRegistry, delegationHandler, archive, agentFlow);
        var agent = new Agent(options, agentId, isLoading: true, skipRegistry);

        // 4. 反序列化核心/框架模块 + 重建普通模块
        //    skipRestore=true（查看看档）时，委托后端/委托模块以展示模式重建
        DeserializeModules(agent, modulesArray, isDisplayMode: skipRestore);

        // 5. 注入工具 + AiServiceManager（从 toolSourceAgent）
        if (toolSourceAgent is not null)
        {
            InjectRuntimeDependencies(agent, toolSourceAgent);
        }

        // 5b. 重建 DelegationHandlerModule 映射（DeserializeModules 后后端模块已就绪，映射字典需从实例重建）
        agent.DelegationHandler?.RebuildMappings(agent);

        // 5c. Config Remerge（DeserializeModules 恢复 RoleModule + ConfigModule 后需重新合并配置覆盖）
        agent.Config?.ConfigSystem?.Remerge();

        // F1: 反序列化完成后请求树刷新——Agent 构造末尾即注册（树快照在 Role 恢复前已生成，role 空壳），
        // 此处重建树快照修正 role 显示名（唤醒/读档路径）。
        if (!skipRegistry)
            AgentRegistry.RequestTreeRefresh();

        // 5d. MCP 重连（fire-and-forget，不阻塞读档恢复）。查看看档跳过。
        if (!skipRestore)
        {
            var mcpModule = agent.AllModules.OfType<McpConnectionModule>().FirstOrDefault();
            if (mcpModule is not null && mcpModule.HasPendingReconnect)
            {
                _ = mcpModule.ReconnectAsync();
            }

            // 5d2. 动态工具包恢复（G2/I6-b）：读档后重新加载已归档的工具包（每个 agent 单独编译，失败容忍）。
            var dynamicModule = agent.AllModules.OfType<DynamicToolModule>().FirstOrDefault();
            if (dynamicModule is not null && dynamicModule.HasPendingRestore)
            {
                dynamicModule.RestoreLoadedPackages();
            }
        }

        // 6. ADR 0027：恢复流程状态（重试 pending 工具 + 恢复委托）。不启动 RunAsync（归调用方）。
        //    原 RestoreArchivedChildren（递归读档子 agent）职责并入此方法的委托分支。
        //    恢复编排为 fire-and-forget（RestorePendingAsync/RestoreDelegationAsync 均不阻塞），
        //    同步执行确保所有恢复任务在本方法返回前已启动。
        //    查看看档（skipRestore=true）跳过恢复编排。
        if (!skipRestore)
            RestoreFlowState(agent);

        return agent;
    }

    /// <summary>反序列化核心/框架模块（从已注册实例）+ 重建普通模块/后端模块（反射创建空壳 → 注册 → Deserialize）。</summary>
    private static void DeserializeModules(Agent agent, JsonArray modulesArray, bool isDisplayMode = false)
    {
        foreach (var item in modulesArray)
        {
            if (item is not JsonObject moduleObj)
                continue;

            var typeName = moduleObj.GetNullableString("typeName");
            if (string.IsNullOrEmpty(typeName))
                continue;

            var data = moduleObj.GetObject("data");
            if (data is null)
                continue;

            if (CoreFrameworkModuleNames.Contains(typeName))
            {
                // 核心/框架模块 → 找已注册实例 → Deserialize
                if (GetCoreFrameworkModule(agent, typeName) is IArchiveSerializable serializable)
                    serializable.Deserialize(data);
            }
            else if (OrdinaryModuleTypes.TryGetValue(typeName, out var moduleType))
            {
                // 普通模块 → 反射创建空壳 → 注册 → 注册贡献者 → Deserialize
                var shell = (ModuleBase)Activator.CreateInstance(moduleType, nonPublic: true)!;

                // 展示模式：委托后端/委托模块设 IsDisplayMode=true（在 Deserialize 前设置，ReadArchive 据此跳过运行时重建）
                if (isDisplayMode)
                {
                    if (shell is DelegationBackendModule dbm)
                        dbm.IsDisplayMode = true;
                    else if (shell is DelegationModule dm)
                        dm.IsDisplayMode = true;
                }

                // 后端模块走专属注册路径（BackendModuleBase 被 Register 排斥）
                if (shell is BackendModuleBase backendShell)
                {
                    agent.RegisterBackendModule(backendShell);
                }
                else
                {
                    shell.Register(agent);
                }

                if (shell is IContextContributor contributor)
                    agent.ContextManager!.RegisterContributor(contributor);
                if (shell is IToolVisibilityContributor visibilityContributor)
                    agent.ToolRegistry!.RegisterVisibilityContributor(visibilityContributor);
                if (shell is IToolProvider provider)
                    agent.ToolRegistry!.RegisterProvider(provider);

                if (shell is IArchiveSerializable serializable)
                    serializable.Deserialize(data);
            }
        }
    }

    /// <summary>从 toolSourceAgent 注入 AiServiceManager + 从全局注册表全量拉取框架工具。</summary>
    private static void InjectRuntimeDependencies(Agent agent, Agent toolSourceAgent)
    {
        // 注入 AiServiceManager（共享单例）
        agent.AiService!.Manager = toolSourceAgent.AiService!.Manager;

        // 从全局注册表全量拉取框架级全局静态工具（不做白名单过滤，可见性由可见性机制检查）
        agent.ToolRegistry!.LoadFrameworkTools();
    }

    /// <summary>
    /// 恢复流程状态（ADR 0027 静态方法）。
    /// 遍历 AgentFlowModule.ArchivedBlockingLayers 分类恢复：
    /// - 情况1（空闲，无 pending）：直接返回（不触发流程）。
    /// - 情况2（工具执行中）：非委托工具 → ToolFunction.RestorePendingAsync（fire-and-forget）；
    ///   委托工具 → RestoreDelegationAsync（读档子 Agent + 启动，fire-and-forget）。
    /// 委托分支负责递归读档子 Agent（BuildAgentFromArchive 内部会再调 RestoreFlowState）。
    /// 不启动 RunAsync（归调用方：顶层宿主 / 子由 RestoreDelegationAsync）。
    /// 恢复编排为 fire-and-forget，同步执行确保所有恢复任务在返回前已启动。
    /// </summary>
    internal static void RestoreFlowState(Agent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);

        var blockingLayers = agent.AgentFlow?.ArchivedBlockingLayers;
        if (blockingLayers is null || blockingLayers.Count == 0)
        {
            // 情况1（空闲）：无 pending 工具 → 不启动流程
            return;
        }

        // 情况2（工具执行中）：遍历阻塞执行表分类恢复
        // 委托 layer 的 IsAsync 查询表（按 LayerId 查 IsAsync）
        var layerIsAsyncMap = new Dictionary<string, bool>();
        foreach (var entry in blockingLayers)
        {
            layerIsAsyncMap[entry.LayerId] = entry.IsAsync;
        }

        foreach (var entry in blockingLayers)
        {
            // 恢复 layer 的 IsAsync 标记（layer 不存在则创建），确保 RestorePendingAsync 注册的 Handle
            // 在完成时由 ToolExecutionSystem 按正确 IsAsync 投递/不投递 LayerCompleteSignal
            agent.ToolRegistry?.SetLayerAsync(entry.LayerId, entry.IsAsync);

            foreach (var toolCallId in entry.PendingToolCallIds)
            {
                // 从 ConversationModule 遍历 ParseResultEntry，找 ToolCallRecord.ToolCallId 匹配
                var (call, ownerEntry) = FindToolCall(agent, toolCallId);
                if (call is null || ownerEntry is null)
                    continue; // 找不到记录，跳过

                var toolFunction = agent.ToolRegistry?.GetToolFromAnyProvider(call.FunctionName);
                if (toolFunction is null)
                    continue; // 工具未注册，跳过

                // ADR 0027：按 RestoreStrategy 分流
                if (toolFunction.RestoreStrategy == RestoreStrategy.Delegation)
                {
                    // 委托分支：跳过 RestorePendingAsync，委托恢复在 RestorePendingDelegations 统一处理
                    continue;
                }

                // Normal：fire-and-forget 调 RestorePendingAsync（重建 Handle 重新执行，信号由 ToolExecutionSystem 自动投递）
                // H6 修复：观察 fire-and-forget Task 异常，防止未观察异常 + CancellationToken.None 导致恢复挂起
                _ = ObserveRestoreAsync(toolFunction, call, ownerEntry, agent, entry.LayerId);
            }
        }

        // 委托恢复：遍历 DelegationBackendModule，筛选 !HasReport && ChildArchiveId 非空 → 后端 RestoreAsync
        foreach (var backendModule in agent.GetModules<DelegationBackendModule>())
        {
            if (backendModule.HasReport)
                continue;

            // SubAgent 后端：需 ChildArchiveId 非空才恢复
            // InternalDelegation 后端：IsActive=true 即需恢复（无 ChildArchiveId）
            if (backendModule is InternalDelegationBackendModule internalBackend)
            {
                if (!internalBackend.IsActive)
                    continue;
            }
            else
            {
                if (string.IsNullOrEmpty(backendModule.ChildArchiveId))
                    continue;
            }

            var restoreHandle = new DelegationHandle(
                backendModule.DelegationId,
                onAbort: () => backendModule.BackendSystem?.Abort(),
                onArchive: () => backendModule.BackendSystem?.Archive());
            backendModule.SetHandle(restoreHandle);

            // fire-and-forget 恢复执行
            _ = backendModule.BackendSystem?.RestoreAsync(restoreHandle)!;
        }

        // 旧路径兼容：遍历 ReportModule 恢复
        RestorePendingDelegations(agent, layerIsAsyncMap);
    }

    /// <summary>
    /// H6 修复：观察 fire-and-forget RestorePendingAsync 的异常。
    /// 恢复失败时投递 FlowErrorEvent + LayerCompleteSignal，避免 layer 永不完成。
    /// </summary>
    private static async Task ObserveRestoreAsync(
        Orange.Ams.Tools.ToolFunction toolFunction,
        Orange.Ams.Context.Records.ToolCallRecord call,
        Orange.Ams.Context.ParseResultEntry ownerEntry,
        Agent agent,
        string layerId,
        CancellationToken ct = default)
    {
        try
        {
            await toolFunction.RestorePendingAsync(call, ownerEntry, agent, layerId, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ArchiveSystem] RestorePendingAsync 异常: tool={call.FunctionName}, layer={layerId}: {ex.GetType().Name}: {ex.Message}");
            agent.AgentFlow?.PostFlowEvent(new FlowErrorEvent(ex));
            // 恢复失败时仍需投递 LayerCompleteSignal，否则 RunFlowSystem 永久等待
            agent.AgentFlow?.PostSignal(new LayerCompleteSignal(layerId));
        }
    }

    /// <summary>从 ConversationModule 遍历 ParseResultEntry，找 ToolCallRecord.ToolCallId 匹配的记录。</summary>
    private static (Orange.Ams.Context.Records.ToolCallRecord? Call, Orange.Ams.Context.ParseResultEntry? OwnerEntry) FindToolCall(
        Agent agent, string toolCallId)
    {
        foreach (var containerEntry in agent.Conversation!.Entries)
        {
            if (containerEntry is Orange.Ams.Context.ParseResultEntry parseEntry)
            {
                foreach (var (call, _) in parseEntry.GetToolRecords())
                {
                    if (call.ToolCallId == toolCallId)
                        return (call, parseEntry);
                }
            }
        }
        return (null, null);
    }

    /// <summary>
    /// 恢复 pending 委托：遍历 ReportModule（!HasReport && ChildArchiveId 非空），
    /// 读档子 Agent（递归，子的 RestoreFlowState 自动执行）→ fire-and-forget 调 RestoreDelegationAsync。
    /// </summary>
    /// <summary>
    /// 恢复 pending 委托——MIGRATION：旧路径（ReportModule + HandlerSystem）已废弃。
    /// Pending 委托恢复由 SubAgentBackendSystem.RestoreAsync 自行接管。
    /// </summary>
    private static void RestorePendingDelegations(Agent agent, IReadOnlyDictionary<string, bool> layerIsAsyncMap)
    {
        // MIGRATION: 旧路径已死代码化。pending 委托恢复由后端 System 自行接管。
    }

    /// <summary>按 typeName 获取 Agent 上已注册的核心/框架模块实例。</summary>
    private static IArchiveSerializable? GetCoreFrameworkModule(Agent agent, string typeName)
    {
        return typeName switch
        {
            nameof(ConfigModule) => agent.Config,
            nameof(RoleModule) => agent.Role,
            nameof(InstructionModule) => agent.Instruction,
            nameof(ContextManagerModule) => agent.ContextManager,
            nameof(ConversationModule) => agent.Conversation,
            nameof(AiServiceModule) => agent.AiService,
            nameof(ToolRegistryModule) => agent.ToolRegistry,
            nameof(DelegationHandlerModule) => agent.DelegationHandler,
            nameof(ArchiveModule) => agent.Archive,
            nameof(AgentFlowModule) => agent.AgentFlow,
            _ => null,
        };
    }

    // ═══════════════════════════════════════════
    //  Reactivate
    // ═══════════════════════════════════════════

    /// <summary>
    /// 唤醒——读档重建子 agent + replace/inject 委托内容。
    /// 唤醒后续由 SubAgentBackendSystem.RestoreAsync 接管（由 ReactivateChildAsync 调用）。
    /// </summary>
    /// <param name="archiveId">子 agent 存档 ID。</param>
    /// <param name="mode">唤醒模式（Replace 替换委托 / Inject 注入消息）。</param>
    /// <param name="content">replace 模式为 delegationJson；inject 模式为 injectionJson。</param>
    /// <param name="delegationType">委托类型 TypeId（replace 模式用于查 DelegationDefinition 格式化；inject 忽略）。</param>
    public Agent Reactivate(string archiveId, ReactivateMode mode, string content, string? delegationType = null)
    {
        ArgumentNullException.ThrowIfNull(content);

        // 1. 读档重建子 agent（含子树，工具从父注入）
        var agent = Load(archiveId);

        // 2. 获取旧 DelegationModule
        var oldDelegation = agent.GetModule<DelegationModule>()
            ?? throw new InvalidOperationException("存档中无 DelegationModule，无法唤醒");

        // 3. 按模式构造新 DelegationModule（新未取消 LinkedCts）
        var newLinkedCts = new CancellationTokenSource();
        DelegationModule newDelegation;

        if (mode == ReactivateMode.Replace)
        {
            if (string.IsNullOrEmpty(delegationType))
                throw new ArgumentException("replace 模式需要 delegationType", nameof(delegationType));

            var definition = DelegationTypeRegistry.Get(delegationType)
                ?? throw new InvalidOperationException($"委托类型 '{delegationType}' 未注册");

            var parentHandler = oldDelegation.ParentDelegationHandler
                ?? AgentRegistry.Get(oldDelegation.ParentAgentId)?.DelegationHandler;
            if (parentHandler is null)
                throw new InvalidOperationException("父委托管理模块不可用，无法唤醒");

            var newFormatted = DelegationFormatter.Format(definition, content);
            newDelegation = new DelegationModule(parentHandler, delegationType, newFormatted, newLinkedCts);
        }
        else // Inject
        {
            var parentHandler = oldDelegation.ParentDelegationHandler
                ?? AgentRegistry.Get(oldDelegation.ParentAgentId)?.DelegationHandler;
            if (parentHandler is null)
                throw new InvalidOperationException("父委托管理模块不可用，无法唤醒");

            // 保留原委托内容 + 新未取消 LinkedCts
            newDelegation = new DelegationModule(
                parentHandler, oldDelegation.DelegationTypeId, oldDelegation.FormattedDelegation, newLinkedCts);
            // 注入文本由 SubAgentBackendSystem.RestoreAsync 经 SubmitUserInput 注入首个信号驱动子 Agent，
            // RunFlowSystem 会自动 AddUserInput 到对话历史——此处不再直接写 ConversationModule，避免重复。
        }

        // 4. 注销旧 DelegationModule
        agent.RemoveModule(oldDelegation);
        agent.ContextManager!.UnregisterContributor(oldDelegation);
        oldDelegation.LinkedCts.Dispose();

        // 5. 注册新 DelegationModule
        newDelegation.Register(agent);
        agent.ContextManager!.RegisterContributor(newDelegation);

        return agent;
    }

    /// <summary>
    /// 保存二进制附件到存档目录（S2b：.db 文件备份）。
    /// </summary>
    /// <param name="archiveBaseDir">存档根目录（如 {workspaceRoot}/archives）。</param>
    /// <param name="archiveId">完整存档 ID（{agentId}#{version}）。</param>
    /// <param name="relativePath">存档内相对路径（如 tkb/{mainAgentId}.db）。</param>
    /// <param name="sourcePath">源文件路径。</param>
    public static void SaveBinaryAttachment(string archiveBaseDir, string archiveId, string relativePath, string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveBaseDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveId);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        if (!File.Exists(sourcePath))
            throw new FileNotFoundException($"源文件不存在: {sourcePath}");

        // 路径净化：规范化 + 拒绝 .. 穿越 + 锁定在存档根目录内
        var sanitizedPath = SanitizePath(relativePath);
        var destPath = Path.GetFullPath(Path.Combine(archiveBaseDir, archiveId, sanitizedPath));

        // 二次校验：确保目标路径在存档根目录内
        var fullArchiveBase = Path.GetFullPath(archiveBaseDir);
        if (!destPath.StartsWith(fullArchiveBase + Path.DirectorySeparatorChar))
            throw new InvalidOperationException($"路径穿越被拒绝: {relativePath}");

        var destDir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        File.Copy(sourcePath, destPath, overwrite: true);
    }

    /// <summary>
    /// 从存档目录加载二进制附件（S2b：.db 文件恢复）。
    /// </summary>
    /// <param name="archiveBaseDir">存档根目录。</param>
    /// <param name="archiveId">完整存档 ID。</param>
    /// <param name="relativePath">存档内相对路径。</param>
    /// <param name="targetPath">目标文件路径。</param>
    public static void LoadBinaryAttachment(string archiveBaseDir, string archiveId, string relativePath, string targetPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveBaseDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveId);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        // 路径净化
        var sanitizedPath = SanitizePath(relativePath);
        var sourcePath = Path.GetFullPath(Path.Combine(archiveBaseDir, archiveId, sanitizedPath));

        // 二次校验
        var fullArchiveBase = Path.GetFullPath(archiveBaseDir);
        if (!sourcePath.StartsWith(fullArchiveBase + Path.DirectorySeparatorChar))
            throw new InvalidOperationException($"路径穿越被拒绝: {relativePath}");

        if (!File.Exists(sourcePath))
            throw new FileNotFoundException($"存档附件不存在: {sourcePath}");

        var targetDir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(targetDir))
            Directory.CreateDirectory(targetDir);

        File.Copy(sourcePath, targetPath, overwrite: true);
    }

    /// <summary>路径净化：规范化、拒绝 .. 穿越。</summary>
    private static string SanitizePath(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/');
        var segments = normalized.Split('/');

        // 拒绝 .. 穿越
        foreach (var seg in segments)
        {
            if (seg == "..")
                throw new ArgumentException($"路径穿越被拒绝: {relativePath}");
        }

        // 清理空段
        var clean = string.Join(Path.DirectorySeparatorChar.ToString(), segments.Where(s => s.Length > 0));
        return clean;
    }

    /// <summary>渲染注入文本为"轻量标题 + content 原样"，供 inject 模式下首个 UserInputSignal 使用。</summary>
    internal static string RenderInjection(string injectionJson)
    {
        return "## 任务修正/补充\n\n" + injectionJson;
    }
}
