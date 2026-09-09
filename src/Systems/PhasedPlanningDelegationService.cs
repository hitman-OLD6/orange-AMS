using System.Text.Json;

using Orange.Ams.Handles;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams.Systems;

/// <summary>
/// 多阶段委托后端服务——继承 SubAgentDelegationService。
/// 执行流程：创建子 Agent（初始 Role=PhaseRoleIds[0]）→ 注入 DelegationModule + PhaseManagementModule + PlanDocumentModule →
/// 启动 RunAsync → await 退出 → 读汇报 → 归档 → handle.SetReport。
/// 阶段管理逻辑由 PhaseManagementModule 承载（服务创建并注册到 child agent）。
/// PhaseConfig 非持久化（读档后服务从已恢复的 PhaseManagementModule 读取阶段状态）。
/// </summary>
public class PhasedPlanningDelegationService : SubAgentDelegationService
{
    /// <summary>阶段管理配置（非持久化，供服务初始创建 PhaseManagementModule）。读档后为 null。</summary>
    internal PhaseManagementConfig? PhaseConfig { get; set; }

    public PhasedPlanningDelegationService(
        Agent owner,
        string delegationId,
        string delegationTypeId,
        PhaseManagementConfig phaseConfig,
        DelegationRequest request)
        : base(owner, delegationId, delegationTypeId, boundRoleId: "", delegationConfigs: null, request)
    {
        PhaseConfig = phaseConfig ?? throw new ArgumentNullException(nameof(phaseConfig));
    }

    // ═══════════════════════════════════════════
    //  IDelegationService 实现（覆写多阶段编排）
    // ═══════════════════════════════════════════

    public override async Task ExecuteAsync(AgentHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        Agent? childAgent = null;
        try
        {
            // 1. 查委托类型定义 + 格式化委托内容
            var def = DelegationTypeRegistry.Get(DelegationTypeId)
                ?? throw new InvalidOperationException($"委托类型 '{DelegationTypeId}' 未注册");
            var formattedDelegation = DelegationFormatter.Format(def, DelegationJson);

            // 2. 组装子 Agent 选项（防护：PhaseConfig 不能为空）
            if (PhaseConfig is null || PhaseConfig.PhaseRoleIds.Length == 0)
                throw new InvalidOperationException("PhaseConfig 为空或 PhaseRoleIds 为空，无法启动多阶段委托");

            var phaseConfig = PhaseConfig;

            // grill 模式检测
            bool taskGrillEnabled = CanUseGrill && IsGrillModeEnabled();
            bool grillAlignmentEnabled = taskGrillEnabled && UseGrill;
            RoleDefinition? grillAligner = null;

            if (grillAlignmentEnabled)
            {
                grillAligner = RoleDefinitionRegistry.Get("GrillAlignerRole");
                if (grillAligner is null)
                    grillAlignmentEnabled = false;
            }

            var initialRoleDef = grillAlignmentEnabled && grillAligner is not null
                ? grillAligner
                : RoleDefinitionRegistry.Get(phaseConfig.PhaseRoleIds[0])
                    ?? throw new InvalidOperationException($"Role '{phaseConfig.PhaseRoleIds[0]}' 未注册");
            var childOptions = grillAlignmentEnabled && grillAligner is not null
                ? AssembleChildOptionsWithGrill(grillAligner)
                : AssembleChildOptions(initialRoleDef);
            childAgent = AgentBuilder.Create(childOptions);
            childAgent.AgentTask = Owner.AgentTask;

            // hook：onChildCreated
            RunHook("onChildCreated", childAgent);

            // 3. 记录 ChildAgentId + 填充句柄运行主体
            ChildAgentId = childAgent.Id;
            handle.SetTargetAgent(childAgent);

            // 4. 创建 LinkedCts + 注入 DelegationModule
            //    中止过快修复：从服务级取消源 ServiceCts 链接（与 SubAgentDelegationService 一致）。
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ServiceCts.Token);
            LinkedCts = linkedCts;
            var backendTimeout = ResolveBackendTimeout();

            handle.Initialize(linkedCts.Token);
            handle.OnStart();
            var delegationModule = new DelegationModule(handle.DelegationId, DelegationTypeId, formattedDelegation, linkedCts, Owner.Id, backendTimeout);
            delegationModule.Register(childAgent);
            childAgent.ContextManager!.RegisterContributor(delegationModule);

            // 4b. grill 基础设施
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
                    var grillDelegation = new GrillDelegationModule(phaseConfig.PhaseRoleIds[0]);
                    grillDelegation.Register(childAgent);
                }

                ContextPromptModule.RegisterIfNeeded(childAgent);
            }

            // 4c. 创建并注册 PhaseManagementModule
            var phaseMgmt = new PhaseManagementModule(phaseConfig);
            phaseMgmt.Register(childAgent);
            childAgent.ContextManager!.RegisterContributor(phaseMgmt);

            // 5. 注入 PlanDocumentModule
            var planModule = new PlanDocumentModule();
            planModule.Register(childAgent);
            childAgent.ContextManager!.RegisterContributor(planModule);

            // 8. 请求树刷新
            AgentRegistry.RequestTreeRefresh();

            DelegationEvents.RaiseDelegationStarted(Owner.Id, childAgent.Id);

            // 9. 配置合并
            childAgent.Config?.ConfigSystem?.Remerge();

            // 9b. 启动父侧兜底超时（阶段6：委托超时自持于子 agent AgentFlowModule，父侧仅兜底）
            StartFallbackTimeout(backendTimeout);

            // hook：onChildReady
            RunHook("onChildReady", childAgent);

            // 10. 启动子 Agent 流程
            var childRunTask = childAgent.AgentFlow!.RunAsync(handle);

            // 11. 投递轻量驱动信号
            childAgent.AgentFlow!.SubmitUserInput("请按 Goal 模块中的委托开始执行。");

            // 12. 等待子 Agent 退出
            await childRunTask.ConfigureAwait(false);

            // 12b. 取消 LinkedCts（子 agent 流程已退出，解除委托）
            linkedCts.Cancel();

            // 13. 归档子 Agent
            ArchiveChild(childAgent, ArchiveReason.ReportSubmitted, handle);

            // hook：onDelegationCompleted
            RunHook("onDelegationCompleted", childAgent, report: CurrentReport(childAgent));

            // 14. 读汇报 -> handle.SetReport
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
            var errorJson = JsonSerializer.Serialize(new { error = ex.Message, stackTrace = ex.StackTrace, type = ex.GetType().Name, summary = "委托执行异常" });
            handle.SetReport(new Report("Failure", errorJson));
        }
        finally
        {
            StopFallbackTimeout();
        }
    }

    public override async Task ReactivateAsync(AgentHandle newHandle, string mode, string? content)
    {
        ArgumentNullException.ThrowIfNull(newHandle);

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
                childAgent = LoadChildFromArchive(newHandle);
            }

            // 重置唤醒状态；阶段索引仅 replace 模式重置
            ResetForReactivate();
            if (mode == "replace")
            {
                childAgent.GetModule<PhaseManagementModule>()?.ResetToInitialPhase();
            }
            ChildAgentId = childAgent.Id;

            // 获取旧 DelegationModule
            var oldDelegation = childAgent.GetModule<DelegationModule>();
            if (oldDelegation is null)
                throw new InvalidOperationException("存档中无 DelegationModule，无法唤醒");

            // 按模式构造新 DelegationModule（从服务级取消源 ServiceCts 链接）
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
                newDelegation = new DelegationModule(
                    newHandle.DelegationId, DelegationTypeId, oldDelegation.FormattedDelegation, newLinkedCts, Owner.Id, backendTimeout);
            }

            // 替换 DelegationModule
            childAgent.RemoveModule(oldDelegation);
            childAgent.ContextManager!.UnregisterContributor(oldDelegation);
            oldDelegation.LinkedCts.Dispose();

            newDelegation.Register(childAgent);
            childAgent.ContextManager!.RegisterContributor(newDelegation);

            SetHandle(newHandle);

            await OnChildAgentRestoredAsync(childAgent, newLinkedCts.Token).ConfigureAwait(false);
            await ExecuteOnExistingAsync(newHandle, childAgent, newLinkedCts, mode, content).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var errorJson = JsonSerializer.Serialize(new { error = ex.Message, summary = "唤醒失败" });
            newHandle.SetReport(new Report("Failure", errorJson));
        }
    }

    public override async Task RestoreAsync(AgentHandle handle, AgentArchiveMetadata? archiveMeta = null)
    {
        ArgumentNullException.ThrowIfNull(handle);

        if (archiveMeta?.ChildArchiveId is null && handle is null)
            return;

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
            }

            ChildAgentId = childAgent.Id;

            var delegationModule = childAgent.GetModule<DelegationModule>();
            if (delegationModule is null)
                return;

            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ServiceCts.Token);
            LinkedCts = linkedCts;
            delegationModule.ReplaceLinkedCts(linkedCts);
            delegationModule.Timeout = ResolveBackendTimeout(); // 阶段6：读档 DelegationModule 无 Timeout，恢复时重新注入

            SetHandle(handle);

            if (delegationModule.HasReport)
            {
                handle.SetReport(new Report(delegationModule.ReportTypeId ?? "Success", delegationModule.ReportJson ?? "{}"));
                return;
            }

            // 恢复到正确阶段的 Role（同步切换）
            var phaseMgmt = childAgent.GetModule<PhaseManagementModule>();
            if (phaseMgmt is not null
                && phaseMgmt.CurrentPhaseIndex >= 0
                && phaseMgmt.CurrentPhaseIndex < phaseMgmt.PhaseRoleIds.Length)
            {
                var currentRoleId = phaseMgmt.PhaseRoleIds[phaseMgmt.CurrentPhaseIndex];
                childAgent.Role?.SwitchRole(currentRoleId);
            }
            else
            {
                Console.Error.WriteLine(
                    $"[PhasedPlanningDelegationService] 恢复阶段 Role 失败：阶段索引越界（index={phaseMgmt?.CurrentPhaseIndex}, count={phaseMgmt?.PhaseRoleIds.Length}），跳过角色切换");
            }
            childAgent.Config?.ConfigSystem?.Remerge();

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
                        var errorJson = JsonSerializer.Serialize(new { error = ex.Message, summary = "读档恢复异常" });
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

    /// <summary>从存档读档重建子 Agent（复用基类经 ArchiveSystem 路径）。</summary>
    private Agent LoadChildFromArchive(AgentHandle handle, AgentArchiveMetadata? archiveMeta = null)
    {
        var archiveId = archiveMeta?.ChildArchiveId;
        if (string.IsNullOrEmpty(archiveId))
        {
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
}
