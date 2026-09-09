using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Handles;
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
    /// <summary>句柄元数据存档条目 typeName（分层写入：每 agent 存档写自己持有的子句柄元数据列表）。</summary>
    public const string HandleMetadataTypeName = "HandleMetadata";

    /// <summary>普通模块类型注册表（typeName → Type），供读档反射创建空壳。</summary>
    private static readonly Dictionary<string, Type> OrdinaryModuleTypes = new()
    {
        [nameof(DelegationModule)] = typeof(DelegationModule),
        [nameof(FileWindowModule)] = typeof(FileWindowModule),
        [nameof(TaskConfigModule)] = typeof(TaskConfigModule),
        [nameof(AnswerModule)] = typeof(AnswerModule),
        [nameof(DocManagerModule)] = typeof(DocManagerModule),
        [nameof(GrillDelegationModule)] = typeof(GrillDelegationModule),
        // 主 agent 间委托的 grill 编排模块（所有主 agent 持有，读档需重建）
        [nameof(MainAgentGrillModule)] = typeof(MainAgentGrillModule),
        // AT 标题模块（所有主 agent 持有，读档需重建）
        [nameof(AtTitleModule)] = typeof(AtTitleModule),
        [nameof(InquiryModule)] = typeof(InquiryModule),
        [nameof(InquiryProjectionModule)] = typeof(InquiryProjectionModule),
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

    /// <summary>
    /// 归档互斥锁：防同一 AT 的「空闲自动归档（AutoSave，内核 fire-and-forget）」与「显式归档（保存/销毁并归档）」
    /// 并发写 index.json/存档文件导致的竞态（版本号冲突 + File.WriteAllText 交错写坏文件）。
    /// 主 agent 锁串行化整棵归档树（递归子 agent 归档也在锁内），AutoSave 与 ExternalRequest 依次执行。
    /// </summary>
    private readonly object _archiveGate = new();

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
        lock (_archiveGate)
        {
            return ArchiveCore(agent, reason, relativePath);
        }
    }

    private string ArchiveCore(Agent agent, ArchiveReason reason, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(agent);
        // 销毁守卫：AutoSave 的 fire-and-forget 任务可能在 agent.Destroy() 之后才拿到锁，
        // 此时各模块已置 null，归档已销毁 agent 会写空/损坏存档并覆盖 index——直接跳过。
        if (agent.IsDestroyed)
            return string.Empty;
        var isAuto = reason == ArchiveReason.AutoSave;

        // 1. 递归归档活跃子 agent：
        //    1a. 服务类委托（经 AT 句柄树触发服务 Archive()）——服务类子 agent 不再注册为模块；
        //    1b. 模块类委托（InternalDelegation/Grill，仍注册为模块）——保留 DelegationBackendModule 遍历分支。
        //    子 agent 已销毁/未注册由各服务/后端 Archive() 的 null/destroyed 守卫跳过。
        // 1a. 服务类子 agent（经 AT 句柄树）
        if (agent.AgentTask is not null && agent.MainHandle is not null)
        {
            foreach (var childHandle in agent.AgentTask.Handles.GetChildren<AgentHandle>(agent.MainHandle))
            {
                if (childHandle.BackendSystem is not { } service)
                    continue;
                if (childHandle.TargetAgentId is not Guid childAgentId || childAgentId == Guid.Empty)
                    continue;

                // 计算子 agent 的 relativePath 并设置到服务上，供服务 Archive() 读取
                var childRelativePath = string.IsNullOrEmpty(relativePath)
                    ? $"{agent.Id}/children/{childAgentId}"
                    : $"{relativePath}/children/{childAgentId}";

                if (service is DelegationService ds)
                {
                    ds.ArchiveRelativePath = childRelativePath;
                    // 自动存档时子 agent 归档原因同样用 AutoSave（override 模式，服务优先读取）
                    if (isAuto)
                        ds.ArchiveReasonOverride = ArchiveReason.AutoSave;
                }
                service.Archive();
                if (service is DelegationService ds2)
                {
                    ds2.ArchiveRelativePath = null; // 重置
                    ds2.ArchiveReasonOverride = null; // 重置
                }
            }
        }

        // 1b. 模块类委托（InternalDelegation/Grill 仍注册为模块；ResolveChildAgentId 均返回空，无递归子 agent）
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

        // 3b. 追加句柄元数据条目（S6 分层写入：每 agent 存档写自己持有的子句柄元数据列表，类断裂前 HandleManagerModule 序列化）。
        //     仅写入以本 agent 主句柄为父句柄的子句柄元数据；读档逐层恢复汇总到 AT 内存字典。
        AppendHandleMetadataEntry(agent, modulesArray);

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

        // 6. 主 agent 归档后构建 meta.json + 更新 index.json + 写 at-snapshot.json（阶段 4 G4）
        if (IsMainAgent(agent))
        {
            BuildAndSaveMeta(agent, archiveId);
            UpdateIndex(agent, archiveId, timestamp, isAuto);
            SaveAtSnapshot(agent);
        }

        return archiveId;
    }

    /// <summary>
    /// 写 at-snapshot.json（阶段 4 G4）——主 agent 归档时把 AT 归档快照独立落盘（覆盖式单文件 = 最新版快照，裁定 3-a）。
    /// 快照承载「句柄树元数据 + 每 agent 步骤位置 + 自动激活列表」，供读档恢复句柄元数据/跨 AT 诊断（Q1-a-1）。
    /// meta.json 的 HandleTree 字段不再写入新数据（保留为可空字段做旧存档兼容）。
    /// 无 AT/归档管理器时跳过（不写快照）。
    /// </summary>
    private void SaveAtSnapshot(Agent mainAgent)
    {
        var archiveManager = mainAgent.AgentTask?.ArchiveManager;
        if (archiveManager is null)
            return;
        var nodes = archiveManager.BuildSnapshot(mainAgent);
        var snapshot = Handles.ArchiveManager.SerializeSnapshot(mainAgent.Id, DateTime.UtcNow, nodes);
        Store.SaveSnapshot(mainAgent.Id, snapshot);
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

    /// <summary>判断 agent 是否为主 agent（IsMainAgent 运行时标志；主 agent 间委托后主 agent 亦持多委托容器，故不再用 ParentAgentId 反推）。</summary>
    private static bool IsMainAgent(Agent agent) => agent.IsMainAgent;

    /// <summary>从后端模块获取子 agent ID（模块类后端 InternalDelegation/Grill 返回空；服务类后端已不注册为模块）。</summary>
    private static Guid GetChildAgentId(DelegationBackendModule backendModule)
    {
        return backendModule.ResolveChildAgentId();
    }

    /// <summary>构建并保存 meta.json（阶段 4 G4：HandleTree 不再写入新数据，AT 归档快照改经 <see cref="SaveAtSnapshot"/> 独立落盘 at-snapshot.json）。</summary>
    private void BuildAndSaveMeta(Agent mainAgent, string mainArchiveId)
    {
        var meta = new ArchiveMeta
        {
            MainAgentId = mainAgent.Id,
            LatestArchiveId = mainArchiveId,
            Children = BuildMetaChildren(mainAgent, ""),
            // HandleTree 保留为可空字段做旧存档兼容（旧存档仍有快照可被 DelegationTools 回退读取），不再写入新数据。
        };
        Store.SaveMeta(mainAgent.Id, meta);
    }

    /// <summary>
    /// 追加句柄元数据条目到 agent 存档 modulesArray（S6 分层写入）。
    /// 写入"以本 agent 主句柄为父句柄"的子句柄元数据列表（该 agent 持有的子句柄）。
    /// 无主句柄/归档管理器/子句柄元数据时跳过。
    /// </summary>
    private static void AppendHandleMetadataEntry(Agent agent, JsonArray modulesArray)
    {
        var archiveManager = agent.AgentTask?.ArchiveManager;
        var mainHandleId = agent.MainHandle?.HandleId;
        if (archiveManager is null || mainHandleId is null)
            return;

        var ownedMetadata = archiveManager.GetChildren(mainHandleId);
        if (ownedMetadata.Count == 0)
            return;

        modulesArray.Add(new JsonObject
        {
            ["typeName"] = HandleMetadataTypeName,
            ["data"] = new JsonObject
            {
                ["metadata"] = ArchiveManager.SerializeList(ownedMetadata),
            },
        });
    }

    /// <summary>
    /// 递归构建子 agent 树的 MetaChildEntry 列表——经 <see cref="ArchiveManager"/> 句柄元数据
    /// （服务类委托的 ChildArchiveId/TargetAgentId 已迁句柄元数据；模块类委托无子 agent，不产生条目）。
    /// </summary>
    private List<MetaChildEntry> BuildMetaChildren(Agent parent, string parentRelativePath)
    {
        var children = new List<MetaChildEntry>();
        var archiveManager = parent.AgentTask?.ArchiveManager;
        if (archiveManager is null || parent.MainHandle is null)
            return children;

        var metadata = archiveManager.GetChildren(parent.MainHandle.HandleId);
        foreach (var meta in metadata)
        {
            // 主通道受理句柄元数据（目标 = 同级主 agent，非子 agent）不纳入 meta.json 子树（S2 修复）
            if (meta.IsMainChannel)
                continue;
            if (meta.TargetAgentId is not Guid childAgentId || childAgentId == Guid.Empty)
                continue;

            var childRelativePath = string.IsNullOrEmpty(parentRelativePath)
                ? $"children/{childAgentId}"
                : $"{parentRelativePath}/children/{childAgentId}";

            var childArchiveId = meta.ChildArchiveId ?? "";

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
        var title = mainAgent.GetModule<AtTitleModule>()?.Title ?? "";

        var childAgentIds = new List<Guid>();
        var archiveManager = mainAgent.AgentTask?.ArchiveManager;
        if (archiveManager is not null && mainAgent.MainHandle is not null)
        {
            foreach (var meta in archiveManager.GetChildren(mainAgent.MainHandle.HandleId))
            {
                // 主通道受理句柄元数据（目标 = 同级主 agent）不纳入 ChildAgentIds（S2 修复）
                if (meta.IsMainChannel)
                    continue;
                if (meta.TargetAgentId is Guid childId && childId != Guid.Empty)
                    childAgentIds.Add(childId);
            }
        }

        var existing = index.MainAgents.FirstOrDefault(e => e.AgentId == mainAgent.Id);
        if (existing is not null)
        {
            existing.DisplayName = displayName;
            existing.Title = title;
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
                Title = title,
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
    /// - skipRestore=true：展示模式（委托后端/委托模块 IsDisplayMode=true）+ 跳过 MCP 重连/动态工具包恢复；
    ///   恢复编排已迁入 AgentHandle.Restore()（Q6:b），BuildAgentFromArchive 尾部不再触发，skipRestore 仅作展示模式标记。
    /// - skipRegistry=true：不注册到 AgentRegistry（孤儿 agent 由归档查看器管理生命周期）。
    /// - toolSourceAgent=null：不注入工具/AiServiceManager（查看模式不执行工具）。
    /// - 不递归读档子 agent（查看模式不接恢复编排）。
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
    /// 嵌入读档（Embed Load）——UI 激活归档子 agent 专用（grill/归档子agent激活）。
    /// 与 <see cref="Load"/> 的区别：skipRestore=true（展示模式，不激活生命周期、不启动 RunAsync）。
    /// 与 <see cref="LoadForView"/> 的区别：skipRegistry=false（注册 AgentRegistry，Agent 构造自动
    /// AgentRegistry.Register + RequestTreeRefresh），toolSourceAgent=Owner（父 agent，注入工具 + AiServiceManager）。
    /// 保留存档时的 Agent.Id（父侧 SubAgentBackendModule.ChildAgentId 匹配依赖）。
    /// 生成的空闲态子 agent 嵌入 agent 树原父节点下，供用户阅读上下文；不接收用户输入。
    /// </summary>
    /// <param name="archiveId">子 agent 完整存档 ID（{agentId}#{version}）。</param>
    /// <returns>已注册 AgentRegistry 的空闲态子 agent 实例。</returns>
    public Agent LoadForEmbed(string archiveId)
    {
        var data = Store.Load(archiveId)
            ?? throw new InvalidOperationException($"存档 '{archiveId}' 不存在");
        return BuildAgentFromArchive(Store, data, toolSourceAgent: Owner, skipRestore: true, skipRegistry: false);
    }

    /// <summary>
    /// 从存档数据重建 Agent（静态，供 AgentBuilder.Load 顶层入口 + 递归读档共用）。
    /// </summary>
    /// <param name="store">存档存储后端。</param>
    /// <param name="archiveData">存档 JsonObject。</param>
    /// <param name="toolSourceAgent">工具/AiServiceManager 来源 Agent（子 agent 读档时为父；顶层为 null）。</param>
    /// <param name="skipRestore">展示模式标记（查看看档用，默认 false）；恢复编排已迁入 AgentHandle.Restore()，不控制恢复。</param>
    /// <param name="skipRegistry">是否跳过 AgentRegistry 注册（孤儿 agent 用，默认 false）。</param>
    /// <param name="skipHandleMetadata">是否跳过句柄元数据恢复到 toolSourceAgent（跨 AT 克隆源重建用，避免把源 agent 的句柄元数据污染目标主 agent 的 ArchiveManager，默认 false）。</param>
    internal static Agent BuildAgentFromArchive(IArchiveStore store, JsonObject archiveData, Agent? toolSourceAgent, bool skipRestore = false, bool skipRegistry = false, bool skipHandleMetadata = false)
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

        // 4b. 工作区模块条件注册（读档路径）：DeserializeModules 已恢复 ConfigModule._configs（存档配置快照），
        //     须在下方 Remerge 之前判定——Remerge 会用当前框架配置重建 _configs，会覆盖存档快照（工作区模块读档注册修复）。
        agent.RegisterWorkspaceModuleIfEnabled();

        // 5. 注入工具 + AiServiceManager（从 toolSourceAgent）
        if (toolSourceAgent is not null)
        {
            InjectRuntimeDependencies(agent, toolSourceAgent);
        }

        // 5b. 读档恢复句柄元数据（S6 分层读档：逐层恢复 → 汇总到 AT 内存字典）。
        //      经 toolSourceAgent（父 agent）的 AT 归档管理器恢复本 agent 存档中的句柄元数据。
        //      skipHandleMetadata=true（跨 AT 克隆源重建）时跳过，避免污染目标主 agent 的 ArchiveManager。
        if (!skipHandleMetadata)
            RestoreHandleMetadata(modulesArray, toolSourceAgent);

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

        // 6. R9：恢复流程状态已迁入 AgentHandle.Restore()（Q6:b 静态编排完全删除）。
        //    BuildAgentFromArchive 尾部不再触发恢复——顶层由根句柄 Restore(true) 承担（宿主触发，见实现文档 2），
        //    子 agent 由父句柄经 RestoreAsync 重建后隐式递归。skipRestore 参数保留（兼容既有调用方 + 展示模式标记）。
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

    /// <summary>
    /// 主 agent 读档恢复句柄元数据（R11，S19）——读主 agent 存档中的 HandleMetadata 条目，
    /// 恢复到新 AT 的 ArchiveManager。主 agent 顶层读档（<see cref="BuildAgentFromArchive"/> 用
    /// toolSourceAgent=null）时 <see cref="RestoreHandleMetadata"/> 会跳过，故由 app 层在创建 AT 后调用，
    /// 使根句柄 <c>Restore(true)</c> 能经元数据递归读档子 agent、父 agent 读档后能经句柄元数据定位子 agent 存档取汇报。
    /// </summary>
    /// <param name="store">存档存储后端。</param>
    /// <param name="archiveId">主 agent 完整存档 ID（{agentId}#{version}）。</param>
    /// <param name="archiveManager">主 agent 读档后新建 AT 下辖的归档管理器。</param>
    public static void LoadMainAgentHandleMetadata(IArchiveStore store, string archiveId, Handles.ArchiveManager archiveManager)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(archiveManager);
        ArgumentException.ThrowIfNullOrWhiteSpace(archiveId);

        // 阶段 4 G4：优先读 at-snapshot.json（新存档路径）——快照 nodes 恢复整树句柄元数据（含 StepId）。
        // 单文件 = 最新版快照（裁定 3-a）：激活读档面向 index.LatestArchiveId（最新版），历史版本激活读档用最新快照（已知限制）。
        if (ArchiveIdFormatter.TryParse(archiveId, out var mainAgentId, out _))
        {
            var snapshot = store.LoadSnapshot(mainAgentId);
            if (snapshot is not null)
            {
                var (_, _, nodes) = Handles.ArchiveManager.DeserializeSnapshot(snapshot);
                archiveManager.Restore(nodes.Select(ToHandleMetadata).ToList());
                return;
            }
        }

        // 向后兼容：旧存档（快照在 modulesArray 的 HandleMetadata 条目）走原路径
        var data = store.Load(archiveId);
        if (data is null)
            return;
        var modulesArray = data.GetArray("modules");
        if (modulesArray is null)
            return;
        archiveManager.Restore(ExtractHandleMetadata(modulesArray));
    }

    /// <summary>快照节点 → 句柄元数据（读档恢复用）。快照不承载 Intent/PendingUserInput，统一恢复模型由 StepId 推导（Intent 用默认 StopTerminate）。</summary>
    private static Handles.AgentArchiveMetadata ToHandleMetadata(HandleSnapshotEntry node) => new()
    {
        HandleId = node.HandleId,
        ParentHandleId = node.ParentHandleId,
        TargetAgentId = node.TargetAgentId,
        StepId = node.StepId,
        Intent = Handles.ArchiveIntent.StopTerminate,
        PendingUserInput = null,
        ConversationBoundary = 0,
        Purpose = node.Purpose,
        DelegationTypeId = node.DelegationTypeId,
        ChildArchiveId = node.ChildArchiveId,
        IsMainChannel = node.IsMainChannel,
    };

    /// <summary>
    /// 读档恢复句柄元数据（S6 分层读档）——扫描 agent 存档 modulesArray 中的句柄元数据条目，
    /// 反序列化后经父 agent（toolSourceAgent）的 AT 归档管理器汇总到内存字典。
    /// 无 AT/归档管理器或存档无句柄元数据条目时跳过。
    /// </summary>
    private static void RestoreHandleMetadata(JsonArray modulesArray, Agent? toolSourceAgent)
    {
        var archiveManager = toolSourceAgent?.AgentTask?.ArchiveManager;
        if (archiveManager is null)
            return;
        archiveManager.Restore(ExtractHandleMetadata(modulesArray));
    }

    /// <summary>从 modulesArray 提取句柄元数据条目（S6 分层读档共享解析，主 agent 读档恢复 + 子 agent 分层恢复共用）。</summary>
    private static IReadOnlyList<Handles.AgentArchiveMetadata> ExtractHandleMetadata(JsonArray modulesArray)
    {
        var result = new List<Handles.AgentArchiveMetadata>();
        foreach (var item in modulesArray)
        {
            if (item is not JsonObject moduleObj)
                continue;
            if (moduleObj.GetNullableString("typeName") != HandleMetadataTypeName)
                continue;
            var data = moduleObj.GetObject("data");
            if (data is null)
                continue;
            var metadataArr = data.GetArray("metadata");
            if (metadataArr is null)
                continue;
            result.AddRange(ArchiveManager.DeserializeList(metadataArr));
        }
        return result;
    }

    /// <summary>从 toolSourceAgent 注入 AiServiceManager + 从全局注册表全量拉取框架工具。</summary>
    private static void InjectRuntimeDependencies(Agent agent, Agent toolSourceAgent)
    {
        // 注入 AiServiceManager（共享单例）
        agent.AiService!.Manager = toolSourceAgent.AiService!.Manager;

        // 从全局注册表全量拉取框架级全局静态工具（不做白名单过滤，可见性由可见性机制检查）
        agent.ToolRegistry!.LoadFrameworkTools();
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

            var newFormatted = DelegationFormatter.Format(definition, content);
            newDelegation = new DelegationModule(
                oldDelegation.DelegationId, delegationType, newFormatted, newLinkedCts, oldDelegation.ParentAgentId);
        }
        else // Inject
        {
            // 保留原委托内容 + 新未取消 LinkedCts
            newDelegation = new DelegationModule(
                oldDelegation.DelegationId, oldDelegation.DelegationTypeId, oldDelegation.FormattedDelegation, newLinkedCts, oldDelegation.ParentAgentId);
            // 注入文本由委托后端服务 ReactivateAsync 经 SubmitUserInput 注入首个信号驱动子 Agent，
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
    /// <param name="relativePath">存档内相对路径（如附件文件路径）。</param>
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
