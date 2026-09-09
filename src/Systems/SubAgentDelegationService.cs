using System.Text;
using System.Text.Json.Nodes;

using Orange.Ams.Assets;
using Orange.Ams.Config;
using Orange.Ams.Handles;
using Orange.Ams.Serialization;
using Orange.Ams.Skills;
using Orange.Ams.Steps;
using Orange.Ams.Tools;

namespace Orange.Ams.Systems;

/// <summary>
/// 子 Agent 委托后端服务——通用委托后端（任务级服务，I1 裁定 a）。
/// 迁入原 SubAgentBackendSystem 编排：接收委托 → 创建子 Agent → 启动 RunAsync → await 退出 → 读汇报 → 归档 → handle.SetReport。
/// 服务由 AT 持有、由句柄控制；每委托一个实例（不跨委托存续）。
/// 汇报数据随子 agent 的 DelegationModule 持久化（Q9 裁定 a），服务读子 agent DelegationModule 取汇报。
/// </summary>
public class SubAgentDelegationService : DelegationService, IDelegationService
{
    /// <summary>绑定的 RoleId（从 SubAgentBackendConfig 提取）。</summary>
    public string BoundRoleId { get; }

    /// <summary>委托定义级配置覆盖（黑板 JSON，从 SubAgentBackendConfig 提取，可选）。</summary>
    public IReadOnlyDictionary<string, JsonObject>? DelegationConfigs { get; }

    /// <summary>要预装到子 Agent 的 Skill ID 列表（SubmitDelegation.skills_to_use 透传）。可空 = 不预装。</summary>
    public string[]? SkillIds { get; set; }

    /// <summary>子 Agent 的 Id。</summary>
    public Guid ChildAgentId { get; set; }

    /// <summary>子 Agent 终止开关（linked to parent ct）。运行时对象。</summary>
    public CancellationTokenSource? LinkedCts { get; set; }

    /// <summary>父侧兜底超时 Timer（阶段6，Q29=a）：兜「子 agent 流程启动异常、委托超时计时未启动」的极端情况。运行时对象。</summary>
    private Timer? _fallbackTimeoutTimer;

    /// <summary>父侧兜底超时 buffer（2 分钟）。</summary>
    private static readonly TimeSpan FallbackBuffer = TimeSpan.FromMinutes(2);

    public SubAgentDelegationService(
        Agent owner,
        string delegationId,
        string delegationTypeId,
        string boundRoleId,
        IReadOnlyDictionary<string, JsonObject>? delegationConfigs,
        DelegationRequest request)
        : base(owner, delegationId, delegationTypeId, request)
    {
        BoundRoleId = boundRoleId ?? throw new ArgumentNullException(nameof(boundRoleId));
        DelegationConfigs = delegationConfigs;
        SkillIds = request.SkillIds;
    }

    // ═══════════════════════════════════════════
    //  Virtual Hooks（子类覆写扩展，基类默认空实现）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 子 Agent 完全初始化后、启动 RunAsync 前的扩展点。
    /// 子类覆写以加载 MCP/Skill 等额外能力。基类默认预装 Skill。
    /// </summary>
    protected virtual Task OnChildAgentReadyAsync(Agent childAgent, CancellationToken ct)
        => PreloadSkillIdsAsync(childAgent, ct);

    /// <summary>子 Agent 从归档恢复后、ExecuteOnExistingAsync 前的扩展点。子类覆写以重建 MCP 连接等运行时资源。</summary>
    protected virtual Task OnChildAgentRestoredAsync(Agent childAgent, CancellationToken ct)
        => PreloadSkillIdsAsync(childAgent, ct);

    /// <summary>按服务 SkillIds 预装 Skill 到子 Agent（默认注入）。失败不阻塞委托流程。</summary>
    private async Task PreloadSkillIdsAsync(Agent childAgent, CancellationToken ct)
    {
        if (SkillIds is not { Length: > 0 } skillIds)
            return;

        foreach (var skillId in skillIds)
        {
            try
            {
                await SkillRegistry.LoadIntoAgentAsync(childAgent, skillId, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[SubAgentDelegationService] 预装 Skill '{skillId}' 失败: {ex.Message}");
            }
        }
    }

    // ═══════════════════════════════════════════
    //  父侧兜底超时（阶段6，Q29=a）
    // ═══════════════════════════════════════════

    /// <summary>启动父侧兜底超时（QI38=a：ResolveBackendTimeout 后立即启动，兜底值 = BackendTimeout + 宽限期 + buffer）。</summary>
    protected void StartFallbackTimeout(TimeSpan backendTimeout)
    {
        var fallback = backendTimeout + ReportExtractionModule.GracePeriod + FallbackBuffer;
        _fallbackTimeoutTimer?.Dispose();
        _fallbackTimeoutTimer = new Timer(_ => OnFallbackTimeout(), null, fallback, Timeout.InfiniteTimeSpan);
    }

    /// <summary>父侧兜底超时触发（Q29=a）：Cancel LinkedCts + 汇报 Failure（唯一 ct 取消的超时路径）。</summary>
    private void OnFallbackTimeout()
    {
        try { LinkedCts?.Cancel(); } catch { }
        if (Handle is { } h && !h.ReportTask.IsCompleted)
        {
            h.SetReport(new Report("Failure",
                """{"error":"委托兜底超时","summary":"子 agent 流程异常，父侧兜底超时强制中止"}"""));
        }
    }

    /// <summary>停止父侧兜底超时 Timer（委托结束清理）。幂等。</summary>
    protected void StopFallbackTimeout()
    {
        _fallbackTimeoutTimer?.Dispose();
        _fallbackTimeoutTimer = null;
    }

    // ═══════════════════════════════════════════
    //  IDelegationService 实现
    // ═══════════════════════════════════════════

    /// <summary>
    /// 执行委托——创建子 Agent → 启动流程 → 委托驱动循环 → 读汇报 → 归档 → handle.SetReport。
    /// </summary>
    public virtual async Task ExecuteAsync(AgentHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        Agent? childAgent = null;
        try
        {
            // 1. 查委托类型定义
            var def = DelegationTypeRegistry.Get(DelegationTypeId)
                ?? throw new InvalidOperationException($"委托类型 '{DelegationTypeId}' 未注册");

            // 2. 格式化委托内容（使用服务存储的原始委托 JSON）
            var formattedDelegation = DelegationFormatter.Format(def, DelegationJson);

            // 3. 组装子 Agent 选项
            var roleDefinition = RoleDefinitionRegistry.Get(BoundRoleId)
                ?? throw new InvalidOperationException($"Role '{BoundRoleId}' 未注册");

            // grill 模式检测（V4 自裁定 + 防嵌套死锁：服务类后端均可触发 grill）
            bool taskGrillEnabled = CanUseGrill && IsGrillModeEnabled();
            bool grillAlignmentEnabled = taskGrillEnabled && UseGrill;
            RoleDefinition effectiveRoleDef = roleDefinition;

            if (taskGrillEnabled)
            {
                if (grillAlignmentEnabled)
                {
                    var grillAligner = RoleDefinitionRegistry.Get("GrillAlignerRole");
                    if (grillAligner is not null)
                    {
                        effectiveRoleDef = grillAligner;
                    }
                    else
                    {
                        grillAlignmentEnabled = false; // GrillAlignerRole 未注册 -> 退化为非对齐
                    }
                }
            }

            var childOptions = grillAlignmentEnabled
                ? AssembleChildOptionsWithGrill(effectiveRoleDef)
                : AssembleChildOptions(effectiveRoleDef);
            childAgent = AgentBuilder.Create(childOptions);
            childAgent.AgentTask = Owner.AgentTask; // I1：子 agent 继承父 AT 引用（共享句柄中心）

            // hook：onChildCreated（子 Agent 创建后）
            RunHook("onChildCreated", childAgent);

            // 记录 ChildAgentId + 填充句柄运行主体（I4：TargetAgent 对象引用）
            ChildAgentId = childAgent.Id;
            handle.SetTargetAgent(childAgent);
            // 子 agent 主句柄 = 委托句柄（I10/嵌套委托：子 agent 发起嵌套委托时经 MainHandle 挂嵌套句柄，
            // 句柄树字典以委托句柄为父句柄支持多层；主 agent 递归归档/递归销毁经 MainHandle 枚举子句柄）
            childAgent.MainHandle = handle;

            // 4. 注入 DelegationModule 到子 Agent
            //    中止过快修复：linkedCts 从服务级取消源 ServiceCts 链接（而非 CancellationToken.None），
            //    使 Abort() 在编排任何阶段都能传播取消到子 agent 流程。
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ServiceCts.Token);
            LinkedCts = linkedCts;
            var backendTimeout = ResolveBackendTimeout();

            // 双层初始化阶段 2：linkedCts 作为父 token 链接进句柄（句柄为唯一 ct 来源）
            handle.Initialize(linkedCts.Token);
            handle.OnStart();
            // 阶段6（Q31=a）：委托超时时长经 DelegationModule 传入子 agent（AgentFlowModule 自持计时）
            var delegationModule = new DelegationModule(handle.DelegationId, DelegationTypeId, formattedDelegation, linkedCts, Owner.Id, backendTimeout);
            delegationModule.Register(childAgent);
            childAgent.ContextManager!.RegisterContributor(delegationModule);

            // 5b. grill 基础设施：taskGrillEnabled 时注册 DocManagerModule；grill 对齐流程额外注册 GrillDelegationModule
            if (taskGrillEnabled)
            {
                var parentDocMgr = Owner.GetModule<DocManagerModule>();
                if (parentDocMgr is not null)
                {
                    var docManager = DocManagerModule.CreateForChildAgent(parentDocMgr, childAgent.Id.ToString());
                    docManager.Register(childAgent);
                    childAgent.ContextManager!.RegisterContributor(docManager);
                }

                if (grillAlignmentEnabled)
                {
                    var grillDelegation = new GrillDelegationModule(BoundRoleId);
                    grillDelegation.Register(childAgent);
                }

                ContextPromptModule.RegisterIfNeeded(childAgent);
            }

            // 子 agent 完全初始化后请求树刷新
            AgentRegistry.RequestTreeRefresh();

            // 委托发起事件（仅初始执行流程触发；唤醒/读档恢复不触发）
            DelegationEvents.RaiseDelegationStarted(Owner.Id, childAgent.Id);

            // ADR 0029：Remerge 配置
            childAgent.Config?.ConfigSystem?.Remerge();

            // 6b. virtual hook：子 Agent 就绪（子类可覆写加载 MCP/Skill）
            await OnChildAgentReadyAsync(childAgent, linkedCts.Token).ConfigureAwait(false);

            // hook：onChildReady（启动 RunAsync 前）
            RunHook("onChildReady", childAgent);

            // 6c. 启动父侧兜底超时（阶段6：子 agent 委托超时自持于 AgentFlowModule，父侧仅兜底）
            StartFallbackTimeout(backendTimeout);

            // 7. 启动子 Agent 流程
            var childRunTask = childAgent.AgentFlow!.RunAsync(handle);

            // 8. 投递轻量驱动信号启动流程
            childAgent.AgentFlow!.SubmitUserInput("请按 Goal 模块中的委托开始执行。");

            // 9. 等待子 Agent 退出
            await childRunTask.ConfigureAwait(false);

            // 9b. 取消 LinkedCts（子 agent 流程已退出，解除委托）
            linkedCts.Cancel();

            // 10. 归档子 Agent
            ArchiveChild(childAgent, ArchiveReason.ReportSubmitted, handle);

            // hook：onDelegationCompleted（委托完成，读汇报前）
            RunHook("onDelegationCompleted", childAgent, report: CurrentReport(childAgent));

            // 11. 读汇报 → handle.SetReport（汇报权威在子 agent DelegationModule）
            SetReportFromChild(handle, childAgent, delegationModule);
        }
        catch (OperationCanceledException)
        {
            RunHook("onDelegationAborted", childAgent, abortReason: "OperationCanceled");
            DestroyChildTempAgents(childAgent);
            if (childAgent is not null && ReadChildHasReport(childAgent))
            {
                ArchiveChild(childAgent, ArchiveReason.ReportSubmitted, handle);
                handle.SetReport(ReadChildReport(childAgent) ?? new Report("Success", "{}"));
            }
            else if (IsUserCancelled)
            {
                ArchiveChild(childAgent, ArchiveReason.RuntimeInterrupted, handle);
                handle.SetReport(new Report("UserInterrupted",
                    """{"error":"用户中断","summary":"用户手动中断了委托"}"""));
            }
            else
            {
                ArchiveChild(childAgent, ArchiveReason.RuntimeInterrupted, handle);
                handle.SetReport(new Report("Failure",
                    """{"error":"委托被取消","summary":"委托超时或外部取消"}"""));
            }
        }
        catch (Exception ex)
        {
            RunHook("onDelegationAborted", childAgent, abortReason: ex.Message);
            DestroyChildTempAgents(childAgent);
            ArchiveChild(childAgent, ArchiveReason.RuntimeInterrupted, handle);
            var errorJson = System.Text.Json.JsonSerializer.Serialize(new { error = ex.Message, stackTrace = ex.StackTrace, type = ex.GetType().Name, summary = "委托执行异常" });
            handle.SetReport(new Report("Failure", errorJson));
        }
        finally
        {
            StopFallbackTimeout();
        }
    }

    /// <summary>
    /// 提交中止汇报（I6-a）——子 agent 被用户中止：写 Aborted 汇报到子 agent DelegationModule
    /// （HasReport=true，中止汇报也是汇报，归档归完成汇报类 Q22）+ 句柄 SetReport 提交（父侧 await ReportTask 收到）。
    /// 经步骤 AbortAsync 触发（Step.AbortAsync 经 Owner 委托后端调用）。
    /// </summary>
    public void SubmitAbortReport(string reason)
    {
        var reportJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            error = "Aborted",
            reason,
            summary = "子 agent 被用户中止",
        });

        var childAgent = AgentRegistry.Get(ChildAgentId);
        if (childAgent is not null && !childAgent.IsDestroyed)
        {
            var delegationModule = childAgent.GetModule<DelegationModule>();
            if (delegationModule is not null)
            {
                delegationModule.WriteReport("Aborted", reportJson);
                if (Handle is not null)
                {
                    Handle.SetReport(new Report("Aborted", reportJson));
                    return;
                }
            }
        }

        // 兜底：无子 agent/模块时直接经句柄 SetReport
        Handle?.SetReport(new Report("Aborted", reportJson));
    }

    /// <summary>
    /// 中断委托——取消服务级取消源（<see cref="DelegationService.ServiceCts"/>）+ LinkedCts 双保险。
    /// ServiceCts 保证在编排任何阶段（即使 LinkedCts 尚未创建、句柄尚未 Initialize）都能传播取消。
    /// </summary>
    public override void Abort()
    {
        base.Abort(); // ServiceCts.Cancel()——传播到 linkedCts（从 ServiceCts 链接）→ 句柄 ct → RunFlowSystem
        try
        {
            LinkedCts?.Cancel();
        }
        catch
        {
            // 吞没取消异常
        }
    }

    /// <summary>执行委托定义 hook 脚本（hook 未配置/失败零影响，不阻断主流程）。</summary>
    protected void RunHook(string hookPoint, Agent? childAgent, Report? report = null, string? abortReason = null)
    {
        try
        {
            var def = DelegationTypeRegistry.Get(DelegationTypeId);
            if (def is null)
                return;
            var ctx = new ScriptHookContext
            {
                Agent = childAgent ?? Owner,
                DelegationTypeId = DelegationTypeId,
                DelegationJson = DelegationJson,
                Report = report,
                AbortReason = abortReason,
            };
            ScriptHookRunner.Run(def, hookPoint, ctx);
        }
        catch
        {
            // hook 失败不阻断主流程
        }
    }

    /// <summary>当前委托的汇报（读子 agent DelegationModule，无则 null）。</summary>
    protected static Report? CurrentReport(Agent childAgent)
    {
        var dm = childAgent.GetModule<DelegationModule>();
        return dm is { HasReport: true } ? new Report(dm.ReportTypeId ?? "Success", dm.ReportJson ?? "{}") : null;
    }

    /// <summary>读子 agent DelegationModule 是否有汇报。</summary>
    protected static bool ReadChildHasReport(Agent childAgent)
        => childAgent.GetModule<DelegationModule>() is { HasReport: true };

    /// <summary>读子 agent DelegationModule 的汇报。</summary>
    protected static Report? ReadChildReport(Agent childAgent)
    {
        var dm = childAgent.GetModule<DelegationModule>();
        return dm is { HasReport: true } ? new Report(dm.ReportTypeId ?? "Success", dm.ReportJson ?? "{}") : null;
    }

    /// <summary>从子 agent DelegationModule 读汇报并 SetReport（无汇报则写 Failure 汇报到 DelegationModule）。</summary>
    protected void SetReportFromChild(AgentHandle handle, Agent childAgent, DelegationModule delegationModule)
    {
        if (delegationModule.HasReport)
        {
            // 正常汇报完成写句柄元数据（供读档句柄树一致性）
            RecordHandleMetadata(handle, childAgent, ArchiveIdOf(childAgent));
            handle.SetReport(new Report(delegationModule.ReportTypeId ?? "Success", delegationModule.ReportJson ?? "{}"));
        }
        else
        {
            delegationModule.WriteReport("Failure",
                """{"error":"委托未提交汇报","summary":"子 Agent 终止但未提交汇报"}""");
            handle.SetReport(new Report("Failure", delegationModule.ReportJson!));
        }
    }

    /// <summary>归档委托——归档子 Agent + 登记句柄元数据（ChildArchiveId）。</summary>
    public void Archive()
    {
        var childAgent = AgentRegistry.Get(ChildAgentId);
        if (childAgent is null || childAgent.IsDestroyed)
            return;

        try
        {
            var reason = ArchiveReasonOverride
                ?? (ReadChildHasReport(childAgent) ? ArchiveReason.ReportSubmitted : ArchiveReason.RuntimeInterrupted);
            var archiveId = childAgent.Archive!.ArchiveSystem!.Archive(
                childAgent,
                reason,
                ArchiveRelativePath ?? "");
            if (Handle is not null)
                RecordHandleMetadata(Handle, childAgent, archiveId);
        }
        catch
        {
            // 归档失败不阻塞
        }
    }

    /// <summary>
    /// 唤醒——读档重建子 Agent + 注入新委托内容 + 重新执行。
    /// </summary>
    public virtual async Task ReactivateAsync(AgentHandle newHandle, string mode, string? content)
    {
        ArgumentNullException.ThrowIfNull(newHandle);

        try
        {
            // 读档重审 2026-08-22（R6）：读档一律新建——移除"复用内存实例"分支。
            // 先销毁旧实例（若存在，释放 Agent.Id 供读档重建新实例注册），再读档重建。
            var existingAgent = AgentRegistry.Get(ChildAgentId);
            if (existingAgent is not null && !existingAgent.IsDestroyed)
            {
                existingAgent.Destroy();
            }
            var childAgent = LoadChildFromArchive(newHandle);

            // 读档重建子 agent 补 AgentTask 注入（验收发现：读档重建后 AgentTask 为 null，
            // 导致 WriteReport 汇报写父侧元数据失效）。
            childAgent.AgentTask = Owner.AgentTask;

            // 2. 重置唤醒状态
            ResetForReactivate();

            // 3. 更新 ChildAgentId
            ChildAgentId = childAgent.Id;

            // 4. 获取旧 DelegationModule
            var oldDelegation = childAgent.GetModule<DelegationModule>();
            if (oldDelegation is null)
                throw new InvalidOperationException("存档中无 DelegationModule，无法唤醒");

            // 5. 按模式构造新 DelegationModule
            var newLinkedCts = CancellationTokenSource.CreateLinkedTokenSource(ServiceCts.Token);
            LinkedCts = newLinkedCts;
            var backendTimeout = ResolveBackendTimeout();
            DelegationModule newDelegation;

            if (mode == "replace" && content is not null)
            {
                var def = DelegationTypeRegistry.Get(DelegationTypeId);
                var newFormatted = def is not null
                    ? DelegationFormatter.Format(def, content)
                    : content;
                newDelegation = new DelegationModule(
                    newHandle.DelegationId, DelegationTypeId, newFormatted, newLinkedCts, Owner.Id, backendTimeout);
            }
            else
            {
                // inject 模式：保留原委托内容
                newDelegation = new DelegationModule(
                    newHandle.DelegationId, DelegationTypeId, oldDelegation.FormattedDelegation, newLinkedCts, Owner.Id, backendTimeout);
            }

            // 6. 替换 DelegationModule
            childAgent.RemoveModule(oldDelegation);
            childAgent.ContextManager!.UnregisterContributor(oldDelegation);
            oldDelegation.LinkedCts.Dispose();

            newDelegation.Register(childAgent);
            childAgent.ContextManager!.RegisterContributor(newDelegation);

            // 6b. 重置 grill 轮次计数（唤醒 = 重新执行 = 轮次重计）。
            // 读档唤醒后 GrillDelegationModule 保留超时前的 ReviewRoundCount/GrillRoundCount，
            // 若不清零，重新 SubmitReport 被拒时会跨生命周期累加命中 MaxReviewRounds 轮次门控，
            // 强写 Failure + LinkedCts.Cancel 强杀子 agent，破坏「打回重做」预期。
            // 仅 ReactivateAsync（唤醒）重置；RestoreAsync（崩溃续跑）保留轮次不动。
            childAgent.GetModule<GrillDelegationModule>()?.ResetRoundCounters();

            // 7. 设置新 handle（子 agent 主句柄同步指向新委托句柄，嵌套委托挂载点）
            SetHandle(newHandle);
            childAgent.MainHandle = newHandle;

            // 7b. virtual hook：子 Agent 恢复
            await OnChildAgentRestoredAsync(childAgent, newLinkedCts.Token).ConfigureAwait(false);

            // 8. 重新执行（跳过创建子 Agent——子 Agent 已存在；兜底超时由 ExecuteOnExistingAsync 自持）
            await ExecuteOnExistingAsync(newHandle, childAgent, newLinkedCts, mode, content).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var errorJson = System.Text.Json.JsonSerializer.Serialize(new { error = ex.Message, summary = "唤醒失败" });
            newHandle.SetReport(new Report("Failure", errorJson));
        }
    }

    /// <summary>读档重建——从存档恢复执行状态 + 重建句柄 + 恢复执行。</summary>
    public virtual async Task RestoreAsync(AgentHandle handle, AgentArchiveMetadata? archiveMeta = null)
    {
        ArgumentNullException.ThrowIfNull(handle);

        if (archiveMeta?.ChildArchiveId is null && string.IsNullOrEmpty(ChildArchiveIdOf(archiveMeta)))
            return; // 无存档，无需恢复

        try
        {
            Agent childAgent;

            var existingAgent = AgentRegistry.Get(ChildAgentId);
            if (existingAgent is not null && !existingAgent.IsDestroyed)
            {
                childAgent = existingAgent;
            }
            else
            {
                childAgent = LoadChildFromArchive(handle, archiveMeta);
                if (childAgent is null)
                    return;
                // 读档重建子 agent 补 AgentTask 注入（验收发现：读档重建后 AgentTask 为 null，
                // 导致 WriteReport 汇报写父侧元数据失效）
                childAgent.AgentTask = Owner.AgentTask;
            }

            // 更新 ChildAgentId
            ChildAgentId = childAgent.Id;

            // 获取 DelegationModule
            var delegationModule = childAgent.GetModule<DelegationModule>();
            if (delegationModule is null)
                return;

            // 创建新 LinkedCts（从服务级取消源 ServiceCts 链接，中止可传播）
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ServiceCts.Token);
            LinkedCts = linkedCts;
            delegationModule.ReplaceLinkedCts(linkedCts);
            // 阶段6（Q31=a）：读档 DelegationModule 无 Timeout，恢复时重新注入（供 AgentFlowModule 自持计时）
            delegationModule.Timeout = ResolveBackendTimeout();

            // 设置新 handle（子 agent 主句柄同步指向恢复的委托句柄，嵌套委托挂载点）
            SetHandle(handle);
            childAgent.MainHandle = handle;

            // 恢复执行
            _ = Task.Run(async () =>
            {
                try
                {
                    await OnChildAgentRestoredAsync(childAgent, linkedCts.Token).ConfigureAwait(false);
                    await ExecuteOnExistingAsync(handle, childAgent, linkedCts, mode: null, content: null, archiveMeta).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    if (!handle.ReportTask.IsCompleted)
                    {
                        var errorJson = System.Text.Json.JsonSerializer.Serialize(new { error = ex.Message, summary = "读档恢复异常" });
                        delegationModule.WriteReport("Failure", errorJson);
                        handle.SetReport(new Report("Failure", errorJson));
                    }
                }
            });
        }
        catch
        {
            // 恢复失败不阻塞
        }
    }

    // ═══════════════════════════════════════════
    //  内部方法
    // ═══════════════════════════════════════════

    /// <summary>从存档读档重建子 Agent（经 ArchiveManager/ArchiveSystem）。</summary>
    private Agent LoadChildFromArchive(AgentHandle handle, AgentArchiveMetadata? archiveMeta = null)
    {
        var archiveId = archiveMeta?.ChildArchiveId;
        if (string.IsNullOrEmpty(archiveId))
        {
            // 回退：从服务元数据查询（无 archiveMeta 时按句柄元数据取 ChildArchiveId）
            var meta = Owner.AgentTask?.ArchiveManager?.Find(handle.HandleId);
            archiveId = meta?.ChildArchiveId;
        }
        if (string.IsNullOrEmpty(archiveId))
            throw new InvalidOperationException("无子 Agent 存档 ID，无法读档");

        var childData = Owner.Archive!.Store.Load(archiveId);
        if (childData is null)
            throw new InvalidOperationException($"存档 '{archiveId}' 不存在");

        return ArchiveSystem.BuildAgentFromArchive(Owner.Archive!.Store, childData, Owner);
    }

    /// <summary>从句柄元数据取 ChildArchiveId（无则空）。</summary>
    private static string? ChildArchiveIdOf(AgentArchiveMetadata? archiveMeta) => archiveMeta?.ChildArchiveId;

    /// <summary>取子 agent 最新归档 ID（从 ArchiveManager 句柄元数据；无则空）。</summary>
    private string? ArchiveIdOf(Agent childAgent)
    {
        var meta = Handle is null ? null : Owner.AgentTask?.ArchiveManager?.Find(Handle.HandleId);
        return meta?.ChildArchiveId;
    }

    /// <summary>
    /// 登记/更新句柄元数据（替代原 RecordIdleArchive + SetChildArchiveId + 门户映射）。
    /// 归档/汇报完成时回填 TargetAgentId/DelegationTypeId/ChildArchiveId；保留已有 Purpose/ParentHandleId/Intent。
    /// </summary>
    protected void RecordHandleMetadata(AgentHandle handle, Agent childAgent, string? childArchiveId)
    {
        var archiveManager = Owner.AgentTask?.ArchiveManager;
        if (archiveManager is null)
            return;

        var existing = archiveManager.Find(handle.HandleId);
        archiveManager.Register(new AgentArchiveMetadata
        {
            HandleId = handle.HandleId,
            ParentHandleId = existing?.ParentHandleId ?? Owner.MainHandle?.HandleId,
            TargetAgentId = childAgent.Id,
            Intent = existing?.Intent ?? ArchiveIntent.StopTerminate,
            Purpose = existing?.Purpose,
            DelegationTypeId = DelegationTypeId,
            ChildArchiveId = childArchiveId,
            Reports = existing?.Reports ?? new(),
        });
    }

    /// <summary>在已有子 Agent 上继续执行（唤醒/读档恢复共用）。</summary>
    protected virtual async Task ExecuteOnExistingAsync(
        AgentHandle handle, Agent childAgent, CancellationTokenSource linkedCts,
        string? mode, string? content, AgentArchiveMetadata? archiveMeta = null)
    {
        handle.Initialize(linkedCts.Token);
        handle.OnStart();
        handle.SetTargetAgent(childAgent);

        var delegationModule = childAgent.GetModule<DelegationModule>();

        // Q2：读档恢复（mode=null）且子 agent 已提交汇报（HasReport=true，如对齐阶段汇报）
        // → 不重启流程，直接按已归档汇报收尾（对齐「已完成汇报的子句柄恢复时服务直接 SetReport」）。
        // 无汇报（异常中止：中断/超时/崩溃）仍走下方重启流程，保证对齐者异常中止后能读档续跑。
        if (mode is null && delegationModule is { HasReport: true })
        {
            SetReportFromChild(handle, childAgent, delegationModule);
            return;
        }

        try
        {
            RunHook("onChildRestored", childAgent);

            // 阶段6（Q29=a）：启动父侧兜底超时（委托超时自持于子 agent AgentFlowModule，父侧仅兜底）
            StartFallbackTimeout(ResolveBackendTimeout());

            var childRunTask = childAgent.AgentFlow!.RunAsync(handle);

            if (mode == "replace")
            {
                childAgent.AgentFlow!.SubmitUserInput(
                    "委托已更新，请按 Goal 模块中的新委托开始执行。");
            }
            else if (mode == "inject" && content is not null)
            {
                childAgent.AgentFlow!.SubmitUserInput(
                    ArchiveSystem.RenderInjection(content));
            }
            else
            {
                // G2 裁定（2026-08-18）：恢复分流改为按 StepId——统一恢复模型（Q20-a）的
                // 子 agent 侧推导；旧存档（StepId 缺失）走 default 兜底（继续执行）。
                var stepId = archiveMeta?.StepId;
                if (stepId == StepIds.WaitInput && !string.IsNullOrEmpty(archiveMeta?.PendingUserInput))
                {
                    childAgent.AgentFlow!.SubmitUserInput(archiveMeta.PendingUserInput);
                }
                else if (stepId == StepIds.WaitInput)
                {
                    // 等待输入态：不投递，等用户/父侧驱动
                }
                else
                {
                    childAgent.AgentFlow!.SubmitUserInput("继续执行你的任务。");
                }
            }

            AgentRegistry.RequestTreeRefresh();

            await childRunTask.ConfigureAwait(false);

            linkedCts.Cancel();

            ArchiveChild(childAgent, ArchiveReason.ReportSubmitted, handle);

            RunHook("onDelegationCompleted", childAgent, report: CurrentReport(childAgent));

            if (delegationModule is not null)
                SetReportFromChild(handle, childAgent, delegationModule);
            else
                handle.SetReport(new Report("Failure", """{"error":"委托未提交汇报"}"""));
        }
        catch (OperationCanceledException)
        {
            RunHook("onDelegationAborted", childAgent, abortReason: "OperationCanceled");
            DestroyChildTempAgents(childAgent);
            if (ReadChildHasReport(childAgent))
            {
                ArchiveChild(childAgent, ArchiveReason.ReportSubmitted, handle);
                handle.SetReport(ReadChildReport(childAgent) ?? new Report("Success", "{}"));
            }
            else if (IsUserCancelled)
            {
                ArchiveChild(childAgent, ArchiveReason.RuntimeInterrupted, handle);
                handle.SetReport(new Report("UserInterrupted",
                    """{"error":"用户中断","summary":"用户手动中断了委托"}"""));
            }
            else
            {
                ArchiveChild(childAgent, ArchiveReason.RuntimeInterrupted, handle);
                handle.SetReport(new Report("Failure", """{"error":"委托被取消"}"""));
            }
        }
        catch (Exception ex)
        {
            RunHook("onDelegationAborted", childAgent, abortReason: ex.Message);
            DestroyChildTempAgents(childAgent);
            ArchiveChild(childAgent, ArchiveReason.RuntimeInterrupted, handle);
            var errorJson = System.Text.Json.JsonSerializer.Serialize(new { error = ex.Message, stackTrace = ex.StackTrace, type = ex.GetType().Name });
            handle.SetReport(new Report("Failure", errorJson));
        }
        finally
        {
            StopFallbackTimeout();
        }
    }

    /// <summary>归档子 Agent。归档失败不阻塞。</summary>
    protected void ArchiveChild(Agent? child, ArchiveReason reason, AgentHandle handle)
    {
        if (child is null || child.IsDestroyed)
            return;
        try
        {
            // 子 agent 归档必须落到父主 agent 的 children/ 子目录（非顶层），否则 RebuildIndex
            // 会把子 agent 目录扫成主 agent 条目，误显示在 AT 栏（主菜单）。
            var relativePath = ResolveChildRelativePath(child);
            var archiveId = child.Archive!.ArchiveSystem!.Archive(child, reason, relativePath);
            RecordHandleMetadata(handle, child, archiveId);
        }
        catch
        {
            // 归档失败不阻塞
        }
    }

    /// <summary>
    /// 计算子 agent 的归档 relativePath（相对于 BaseDirectory）——沿 ParentAgentId 链递归到根主 agent，
    /// 构造 "{根主AgentId}/children/{...}/children/{child.Id}"，与 ArchiveSystem.ArchiveCore 递归归档语义一致。
    /// 主 agent 间委托下主 agent 的 ParentAgentId 亦非空，故以 IsMainAgent 为唯一根判据。
    /// </summary>
    private string ResolveChildRelativePath(Agent child)
    {
        var chain = new List<Guid>();
        var current = child;
        while (current is not null && !current.IsMainAgent)
        {
            chain.Add(current.Id);
            var parentId = current.GetModule<DelegationModule>()?.ParentAgentId ?? Guid.Empty;
            current = parentId != Guid.Empty ? AgentRegistry.Get(parentId) : null;
        }
        var rootId = current?.Id ?? Owner.Id;

        var sb = new StringBuilder(rootId.ToString());
        for (int i = chain.Count - 1; i >= 0; i--)
            sb.Append("/children/").Append(chain[i]);
        return sb.ToString();
    }

    /// <summary>销毁子 agent 的临时 agent（grill 临时父/验收者）。幂等。</summary>
    protected static void DestroyChildTempAgents(Agent? child)
    {
        if (child is null || child.IsDestroyed)
            return;
        foreach (var backend in child.GetModules<GrillBackendModule>())
            backend.GetSystem<GrillBackendSystem>()?.Abort();
    }

    /// <summary>组装子 Agent 选项——从原 DelegationHandlerSystem 迁移。</summary>
    protected AgentOptions AssembleChildOptions(RoleDefinition roleDefinition)
    {
        var config = new ConfigModule();

        if (DelegationConfigs is { } delConfigs)
        {
            foreach (var (moduleTypeId, delConfigJson) in delConfigs)
            {
                config.SetAgentOverride(moduleTypeId, ConfigBase.CreateFromJson(moduleTypeId, delConfigJson));
            }
        }

        var role = RoleModule.CreateFrom(roleDefinition);
        var instruction = new InstructionModule();
        var contextManager = new ContextManagerModule();
        var conversation = new ConversationModule();
        var aiService = new AiServiceModule(Owner.AiService!.Manager);
        var toolRegistry = new ToolRegistryModule();
        toolRegistry.LoadFrameworkTools();
        var delegationHandler = new DelegationHandlerModule();
        var archive = new ArchiveModule(Owner.Archive!.Store);
        var agentFlow = new AgentFlowModule();

        return new AgentOptions(
            config, role, instruction, contextManager, conversation,
            aiService, toolRegistry, delegationHandler, archive, agentFlow);
    }

    /// <summary>组装 grill 模式子 Agent 选项。工具从全局注册表全量拉取。</summary>
    protected AgentOptions AssembleChildOptionsWithGrill(RoleDefinition grillAlignerRole)
    {
        var config = new ConfigModule();

        if (DelegationConfigs is { } delConfigs)
        {
            foreach (var (moduleTypeId, delConfigJson) in delConfigs)
            {
                config.SetAgentOverride(moduleTypeId, ConfigBase.CreateFromJson(moduleTypeId, delConfigJson));
            }
        }

        var role = RoleModule.CreateFrom(grillAlignerRole);
        var instruction = new InstructionModule { InjectionMode = InjectionMode.None };
        var contextManager = new ContextManagerModule();
        var conversation = new ConversationModule();
        var aiService = new AiServiceModule(Owner.AiService!.Manager);
        var toolRegistry = new ToolRegistryModule();
        toolRegistry.LoadFrameworkTools();
        var delegationHandler = new DelegationHandlerModule();
        var archive = new ArchiveModule(Owner.Archive!.Store);
        var agentFlow = new AgentFlowModule();

        return new AgentOptions(
            config, role, instruction, contextManager, conversation,
            aiService, toolRegistry, delegationHandler, archive, agentFlow);
    }
}
