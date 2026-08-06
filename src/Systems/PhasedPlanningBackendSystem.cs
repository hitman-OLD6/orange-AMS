using System.Text.Json;

using Orange.Ams.Assets;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 多阶段委托后端 System--IDelegationBackendSystem 实现。
/// 执行流程：创建子 Agent（初始 Role=PhaseRoleIds[0]）-> 注入 DelegationModule + PlanDocumentModule ->
/// 注册共享可见性 handler -> 启动 RunAsync -> await 退出 -> 读汇报 -> 归档 -> handle.SetReport。
/// 参照 SubAgentBackendSystem 模式，增加阶段状态管理和 PlanDocumentModule 注入。
/// </summary>
public sealed class PhasedPlanningBackendSystem : SystemBase, IDelegationBackendSystem
{
    private PhasedPlanningBackendModule Module => (PhasedPlanningBackendModule)Host;

    public PhasedPlanningBackendSystem(PhasedPlanningBackendModule host, Agent owner) : base(host, owner) { }

    // ═══════════════════════════════════════════
    //  IDelegationBackendSystem 实现
    // ═══════════════════════════════════════════

    public async Task ExecuteAsync(DelegationHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        Agent? childAgent = null;
        try
        {
            // 1. 查委托类型定义 + 格式化委托内容
            var def = DelegationTypeRegistry.Get(Module.DelegationTypeId)
                ?? throw new InvalidOperationException($"委托类型 '{Module.DelegationTypeId}' 未注册");
            var formattedDelegation = DelegationFormatter.Format(def, Module.DelegationJson);

            // 2. 组装子 Agent 选项（防护：PhaseConfig 不能为空）
            if (Module.PhaseConfig is null || Module.PhaseConfig.PhaseRoleIds.Length == 0)
                throw new InvalidOperationException("PhaseConfig 为空或 PhaseRoleIds 为空，无法启动多阶段委托");

            var phaseConfig = Module.PhaseConfig;

            // grill 模式检测（V4 自裁定 + 防嵌套死锁：仅 GrillCapableBackendModule 子类可触发 grill）
            // 分离两个关注点：taskGrillEnabled 控制 DocManagerModule 基础设施，grillAlignmentEnabled 控制对齐流程
            bool taskGrillEnabled = Module.CanUseGrill && IsGrillModeEnabled();
            bool grillAlignmentEnabled = taskGrillEnabled && Module.UseGrill;
            RoleDefinition? grillAligner = null;

            if (grillAlignmentEnabled)
            {
                grillAligner = RoleDefinitionRegistry.Get("GrillAlignerRole");
                if (grillAligner is null)
                    grillAlignmentEnabled = false; // GrillAlignerRole 未注册 -> 退化为非对齐
            }

            var initialRoleDef = grillAlignmentEnabled && grillAligner is not null
                ? grillAligner
                : RoleDefinitionRegistry.Get(phaseConfig.PhaseRoleIds[0])
                    ?? throw new InvalidOperationException($"Role '{phaseConfig.PhaseRoleIds[0]}' 未注册");
            var childOptions = grillAlignmentEnabled && grillAligner is not null
                ? AssembleChildOptionsWithGrill(grillAligner)
                : AssembleChildOptions(initialRoleDef);
            childAgent = AgentBuilder.Create(childOptions);

            // hook：onChildCreated（子 Agent 创建后）
            RunHook("onChildCreated", childAgent);

            // 3. 记录 ChildAgentId + 同步映射
            Module.ChildAgentId = childAgent.Id;
            Owner.DelegationHandler?.UpdateChildIdMapping(childAgent.Id, Module);

            // 4. 创建 LinkedCts + 注入 DelegationModule
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken.None);
            Module.LinkedCts = linkedCts;
            var delegationModule = new DelegationModule(Owner.DelegationHandler!, Module.DelegationTypeId, formattedDelegation, linkedCts);
            delegationModule.Register(childAgent);
            childAgent.ContextManager!.RegisterContributor(delegationModule);
            childAgent.ToolRegistry!.RegisterVisibilityContributor(delegationModule);

            // 4b. grill 基础设施：taskGrillEnabled 时注册 DocManagerModule（useGrill=false 也注册，
            //     保证子 agent 发起 useGrill=true 嵌套委托时文档管理可用）
            //     grill 对齐流程：grillAlignmentEnabled 时额外注册 GrillDelegationModule
            if (taskGrillEnabled)
            {
                var parentDocMgr = Owner.GetModule<DocManagerModule>();
                if (parentDocMgr is not null)
                {
                    var docManager = DocManagerModule.CreateForChildAgent(parentDocMgr, childAgent.Id.ToString());
                    docManager.Register(childAgent);
                    childAgent.ContextManager!.RegisterContributor(docManager);
                }

                // Grill 对齐流程模块（仅 useGrill=true 时）
                if (grillAlignmentEnabled)
                {
                    var grillDelegation = new GrillDelegationModule(phaseConfig.PhaseRoleIds[0]);
                    grillDelegation.Register(childAgent);
                    childAgent.ToolRegistry!.RegisterVisibilityContributor(grillDelegation);
                }

                // ContextPromptModule（Role 白名单含 CONTEXT 工具时注册）
                ContextPromptModule.RegisterIfNeeded(childAgent);
            }

            // 4c. 创建并注册 PhaseManagementModule（阶段管理逻辑）
            var phaseMgmt = new PhaseManagementModule(phaseConfig);
            phaseMgmt.Register(childAgent);
            childAgent.ContextManager!.RegisterContributor(phaseMgmt);
            childAgent.ToolRegistry!.RegisterVisibilityContributor(phaseMgmt);

            // 5. 注入 PlanDocumentModule（空 PlanText）
            var planModule = new PlanDocumentModule();
            planModule.Register(childAgent);
            childAgent.ContextManager!.RegisterContributor(planModule);

            // 6. 共享可见性由 PhaseManagementModule.Build() 延迟注册（不再显式调用 RegisterPhaseHandlers）

            // 7. 注册后端模块到父 Agent（delegation section + LoadAgentArchive 门控）
            Owner.ContextManager!.RegisterContributor(Module);
            Owner.ToolRegistry!.RegisterVisibilityContributor(Module);

            // 8. 请求树刷新
            AgentRegistry.RequestTreeRefresh();

            // 委托发起事件（仅初始执行流程触发；唤醒/读档恢复不触发）
            DelegationEvents.RaiseDelegationStarted(Owner.Id, childAgent.Id);

            // 9. 配置合并
            childAgent.Config?.ConfigSystem?.Remerge();

            // 9b. 设置超时保护（替代原 linkedCts.CancelAfter）
            DelegationTimeoutProtection.Setup(Module, childAgent, linkedCts, ResolveBackendTimeout());

            // hook：onChildReady（启动 RunAsync 前）
            RunHook("onChildReady", childAgent);

            // 10. 启动子 Agent 流程
            var flowSystem = childAgent.AgentFlow!.FlowSystem
                ?? throw new InvalidOperationException("子 Agent FlowSystem 未创建");
            var childRunTask = flowSystem.RunAsync(linkedCts.Token);

            // 11. 投递轻量驱动信号启动流程
            // 委托内容由 DelegationModule.Build() 在 goal section 以 User author 注入，
            // 不再经 SubmitUserInput 重复注入到 conversation section（避免 replace 后出现两个不同委托）。
            childAgent.AgentFlow!.SubmitUserInput("请按 Goal 模块中的委托开始执行。");

            // 11b. 启动流程监控（错误空闲走重试+退避，正常空闲走 nag+取消）
            var idleMonitorTask = DelegationFlowMonitor.MonitorAsync(childAgent, Module, linkedCts, linkedCts.Token);

            // 12. 等待子 Agent 退出
            await childRunTask.ConfigureAwait(false);

            // 12a. 清理超时保护资源
            DelegationTimeoutProtection.Cleanup(Module);

            // 12b. 等待监控任务退出
            linkedCts.Cancel();
            try { await idleMonitorTask.ConfigureAwait(false); } catch { }

            // 13. 归档子 Agent
            ArchiveChild(childAgent, ArchiveReason.ReportSubmitted);

            // hook：onDelegationCompleted（委托完成）
            RunHook("onDelegationCompleted", childAgent, report: CurrentReport());

            // 14. 读汇报 -> handle.SetReport
            SetReportFromModule(handle);
        }
        catch (OperationCanceledException)
        {
            // hook：onDelegationAborted
            RunHook("onDelegationAborted", childAgent, abortReason: "OperationCanceled");
            HandleCanceled(handle, childAgent);
        }
        catch (Exception ex)
        {
            DelegationTimeoutProtection.Cleanup(Module);
            // hook：onDelegationAborted
            RunHook("onDelegationAborted", childAgent, abortReason: ex.Message);
            ArchiveChild(childAgent, ArchiveReason.RuntimeInterrupted);
            var errorJson = JsonSerializer.Serialize(new { error = ex.Message, stackTrace = ex.StackTrace, type = ex.GetType().Name, summary = "委托执行异常" });
            Module.WriteReport("Failure", errorJson);
            handle.SetReport(new Report("Failure", errorJson));
        }
    }

    public void Abort()
    {
        try { Module.LinkedCts?.Cancel(); }
        catch { /* 吞没取消异常 */ }
    }

    /// <summary>执行委托定义 hook 脚本（hook 未配置/失败零影响，不阻断主流程）。</summary>
    private void RunHook(string hookPoint, Agent? childAgent, Report? report = null, string? abortReason = null)
    {
        try
        {
            var def = DelegationTypeRegistry.Get(Module.DelegationTypeId);
            if (def is null)
                return;
            var ctx = new ScriptHookContext
            {
                Agent = childAgent ?? Owner,
                DelegationTypeId = Module.DelegationTypeId,
                DelegationJson = Module.DelegationJson,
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

    /// <summary>当前委托的汇报（无则 null）。</summary>
    private Report? CurrentReport()
        => Module.HasReport ? new Report(Module.ReportTypeId ?? "Success", Module.ReportJson ?? "{}") : null;

    public void Archive()
    {
        var childAgent = AgentRegistry.Get(Module.ChildAgentId);
        if (childAgent is null || childAgent.IsDestroyed)
            return;

        try
        {
            // ArchiveReasonOverride 优先（主 agent 自动存档递归时由 ArchiveSystem 设置），否则按汇报状态推断
            var reason = Module.ArchiveReasonOverride
                ?? (Module.HasReport ? ArchiveReason.ReportSubmitted : ArchiveReason.RuntimeInterrupted);
            var archiveId = childAgent.Archive!.ArchiveSystem!.Archive(
                childAgent,
                reason,
                Module.ArchiveRelativePath ?? "");
            Module.SetChildArchiveId(archiveId);

            if (Owner.DelegationHandler is { } handler && !string.IsNullOrEmpty(archiveId))
                handler.UpdateChildArchiveMapping(archiveId, Module);
        }
        catch { /* 归档失败不阻塞 */ }
    }

    public async Task ReactivateAsync(DelegationHandle newHandle, string mode, string? content)
    {
        ArgumentNullException.ThrowIfNull(newHandle);

        if (string.IsNullOrEmpty(Module.ChildArchiveId))
            throw new InvalidOperationException("无子 Agent 存档 ID，无法唤醒");

        var childArchiveId = Module.ChildArchiveId;

        try
        {
            Agent childAgent;

            var existingAgent = AgentRegistry.Get(Module.ChildAgentId);
            if (existingAgent is not null && !existingAgent.IsDestroyed)
            {
                childAgent = existingAgent;
            }
            else
            {
                childAgent = Owner.Archive!.ArchiveSystem!.Load(childArchiveId);
            }

            // 重置汇报字段；阶段索引仅 replace 模式重置（inject 保留当前阶段继续工作）
            Module.ResetForReactivate();
            if (mode == "replace")
            {
                childAgent.GetModule<PhaseManagementModule>()?.ResetToInitialPhase();
            }
            Module.ChildAgentId = childAgent.Id;
            Owner.DelegationHandler?.UpdateChildIdMapping(childAgent.Id, Module);

            // 获取旧 DelegationModule
            var oldDelegation = childAgent.GetModule<DelegationModule>();
            if (oldDelegation is null)
                throw new InvalidOperationException("存档中无 DelegationModule，无法唤醒");

            // 按模式构造新 DelegationModule
            var newLinkedCts = new CancellationTokenSource();
            Module.LinkedCts = newLinkedCts;
            DelegationModule newDelegation;

            if (mode == "replace" && content is not null)
            {
                var def = DelegationTypeRegistry.Get(Module.DelegationTypeId);
                var newFormatted = def is not null
                    ? DelegationFormatter.Format(def, content)
                    : content;
                newDelegation = new DelegationModule(
                    Owner.DelegationHandler!, Module.DelegationTypeId, newFormatted, newLinkedCts);
            }
            else
            {
                newDelegation = new DelegationModule(
                    Owner.DelegationHandler!, Module.DelegationTypeId, oldDelegation.FormattedDelegation, newLinkedCts);
            }

            // 替换 DelegationModule
            childAgent.RemoveModule(oldDelegation);
            childAgent.ContextManager!.UnregisterContributor(oldDelegation);
            oldDelegation.LinkedCts.Dispose();

            newDelegation.Register(childAgent);
            childAgent.ContextManager!.RegisterContributor(newDelegation);

            Module.SetHandle(newHandle);

            DelegationTimeoutProtection.Setup(Module, childAgent, newLinkedCts, ResolveBackendTimeout());

            await ExecuteOnExistingAsync(newHandle, childAgent, newLinkedCts, mode, content).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var errorJson = JsonSerializer.Serialize(new { error = ex.Message, summary = "唤醒失败" });
            Module.WriteReport("Failure", errorJson);
            newHandle.SetReport(new Report("Failure", errorJson));
        }
    }

    public async Task RestoreAsync(DelegationHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        if (string.IsNullOrEmpty(Module.ChildArchiveId))
            return;

        try
        {
            Agent childAgent;

            var existingAgent = AgentRegistry.Get(Module.ChildAgentId);
            if (existingAgent is not null && !existingAgent.IsDestroyed)
            {
                childAgent = existingAgent;
            }
            else
            {
                var childData = Owner.Archive!.Store.Load(Module.ChildArchiveId);
                if (childData is null)
                    return;
                childAgent = ArchiveSystem.BuildAgentFromArchive(Owner.Archive!.Store, childData, Owner);
            }

            Module.ChildAgentId = childAgent.Id;
            Owner.DelegationHandler?.UpdateChildIdMapping(childAgent.Id, Module);

            var delegationModule = childAgent.GetModule<DelegationModule>();
            if (delegationModule is null)
                return;

            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken.None);
            Module.LinkedCts = linkedCts;
            delegationModule.ReplaceLinkedCts(linkedCts);

            Module.SetHandle(handle);

            if (Module.HasReport)
            {
                handle.SetReport(new Report(Module.ReportTypeId ?? "Success", Module.ReportJson ?? "{}"));
                return;
            }

            // 恢复到正确阶段的 Role（同步切换，避免 RoleSwitchSignal 无后续 LayerCompleteSignal 驱动）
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
                // m-14：阶段索引越界不再静默失败（外层 catch 只记 ReadArchive 恢复异常且吞掉）——
                // 显式告警，避免"恢复后角色错位/悬空"难排查
                Console.Error.WriteLine(
                    $"[PhasedPlanningBackendSystem] 恢复阶段 Role 失败：阶段索引越界（index={phaseMgmt?.CurrentPhaseIndex}, count={phaseMgmt?.PhaseRoleIds.Length}），跳过角色切换");
            }
            childAgent.Config?.ConfigSystem?.Remerge();

            DelegationTimeoutProtection.Setup(Module, childAgent, linkedCts, ResolveBackendTimeout());

            _ = Task.Run(async () =>
            {
                try
                {
                    await ExecuteOnExistingAsync(handle, childAgent, linkedCts, mode: null, content: null).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    if (!handle.ReportTask.IsCompleted)
                    {
                        var errorJson = JsonSerializer.Serialize(new { error = ex.Message, summary = "读档恢复异常" });
                        Module.WriteReport("Failure", errorJson);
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

    private async Task ExecuteOnExistingAsync(
        DelegationHandle handle, Agent childAgent, CancellationTokenSource linkedCts,
        string? mode, string? content)
    {
        try
        {
            // hook：onChildRestored（子 Agent 恢复后）
            RunHook("onChildRestored", childAgent);

            var flowSystem = childAgent.AgentFlow!.FlowSystem
                ?? throw new InvalidOperationException("子 Agent FlowSystem 未创建");
            var childRunTask = flowSystem.RunAsync(linkedCts.Token);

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
                // RestoreAsync：无委托内容更新，投递恢复信号驱动流程
                childAgent.AgentFlow!.SubmitUserInput("恢复执行，请继续你的任务。");
            }

            var idleMonitorTask = DelegationFlowMonitor.MonitorAsync(childAgent, Module, linkedCts, linkedCts.Token);

            await childRunTask.ConfigureAwait(false);

            DelegationTimeoutProtection.Cleanup(Module);

            linkedCts.Cancel();
            try { await idleMonitorTask.ConfigureAwait(false); } catch { }

            ArchiveChild(childAgent, ArchiveReason.ReportSubmitted);

            // hook：onDelegationCompleted（恢复执行完成后）
            RunHook("onDelegationCompleted", childAgent, report: CurrentReport());
            SetReportFromModule(handle);
        }
        catch (OperationCanceledException)
        {
            // hook：onDelegationAborted
            RunHook("onDelegationAborted", childAgent, abortReason: "OperationCanceled");
            HandleCanceled(handle, childAgent);
        }
        catch (Exception ex)
        {
            DelegationTimeoutProtection.Cleanup(Module);
            // hook：onDelegationAborted
            RunHook("onDelegationAborted", childAgent, abortReason: ex.Message);
            ArchiveChild(childAgent, ArchiveReason.RuntimeInterrupted);
            var errorJson = JsonSerializer.Serialize(new { error = ex.Message });
            Module.WriteReport("Failure", errorJson);
            handle.SetReport(new Report("Failure", errorJson));
        }
    }

    private void SetReportFromModule(DelegationHandle handle)
    {
        if (Module.HasReport)
        {
            handle.SetReport(new Report(
                Module.ReportTypeId ?? "Success",
                Module.ReportJson ?? "{}"));
        }
        else
        {
            Module.WriteReport("Failure",
                """{"error":"委托未提交汇报","summary":"子 Agent 终止但未提交汇报"}""");
            handle.SetReport(new Report("Failure", Module.ReportJson!));
        }
    }

    private void HandleCanceled(DelegationHandle handle, Agent? childAgent)
    {
        DelegationTimeoutProtection.Cleanup(Module);
        if (Module.HasReport)
        {
            ArchiveChild(childAgent, ArchiveReason.ReportSubmitted);
            handle.SetReport(new Report(
                Module.ReportTypeId ?? "Success",
                Module.ReportJson ?? "{}"));
        }
        else
        {
            ArchiveChild(childAgent, ArchiveReason.RuntimeInterrupted);
            Module.WriteReport("Failure",
                """{"error":"委托被取消","summary":"委托超时或外部取消"}""");
            handle.SetReport(new Report("Failure", Module.ReportJson!));
        }
    }

    private void ArchiveChild(Agent? child, ArchiveReason reason)
    {
        if (child is null || child.IsDestroyed)
            return;
        try
        {
            var archiveId = child.Archive!.ArchiveSystem!.Archive(child, reason);
            Module.SetChildArchiveId(archiveId);

            if (Owner.DelegationHandler is { } handler && !string.IsNullOrEmpty(archiveId))
                handler.UpdateChildArchiveMapping(archiveId, Module);
        }
        catch { /* 归档失败不阻塞 */ }
    }

    /// <summary>组装子 Agent 选项--10 必填模块。</summary>
    private AgentOptions AssembleChildOptions(RoleDefinition initialRoleDefinition)
    {
        var config = new ConfigModule();
        var role = RoleModule.CreateFrom(initialRoleDefinition);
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
    private AgentOptions AssembleChildOptionsWithGrill(RoleDefinition grillAlignerRole)
    {
        var config = new ConfigModule();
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

    /// <summary>
    /// 判断当前 owner 是否启用 grill 模式--向上搜索 agent 树查 TaskConfigModule.EnableGrillMode。
    /// </summary>
    private bool IsGrillModeEnabled()
    {
        var current = Owner;
        while (current is not null)
        {
            var tcm = current.GetModule<TaskConfigModule>();
            if (tcm is not null && tcm.EnableGrillMode)
                return true;
            var dm = current.GetModule<DelegationModule>();
            if (dm is null) break;
            current = AgentRegistry.Get(dm.ParentAgentId);
        }
        return false;
    }

    /// <summary>解析当前委托类型的后端超时：BackendConfig.TimeoutSeconds ?? DefaultDelegationTimeout。</summary>
    private TimeSpan ResolveBackendTimeout()
    {
        var def = DelegationTypeRegistry.Get(Module.DelegationTypeId);
        var config = BackendConfigResolver.Resolve(def?.BackendDefinitionId ?? "", def?.BackendConfigJson);
        if (config?.TimeoutSeconds is { } seconds)
            return TimeSpan.FromSeconds(seconds);
        return Owner.Config!.DefaultDelegationTimeout;
    }

}
