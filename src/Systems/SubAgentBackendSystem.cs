using System.Text;

using Orange.Ams.Assets;
using Orange.Ams.Bridges;
using Orange.Ams.Config;
using Orange.Ams.Serialization;
using Orange.Ams.Skills;
using Orange.Ams.Systems;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 子 Agent 后端 System——通用委托后端。
/// 实现 IDelegationBackendSystem 接口，执行流程：
/// 接收委托 → 创建子 Agent → 启动 RunAsync → await 退出 → 读汇报 → 归档 → handle.SetReport。
/// </summary>
public class SubAgentBackendSystem : SystemBase, IDelegationBackendSystem
{
    private SubAgentBackendModule Module => (SubAgentBackendModule)Host;

    public SubAgentBackendSystem(SubAgentBackendModule host, Agent owner) : base(host, owner) { }

    // ═══════════════════════════════════════════
    //  Virtual Hooks（子类覆写扩展，基类默认空实现）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 子 Agent 完全初始化后、启动 RunAsync 前的扩展点。
    /// 子类覆写以加载 MCP/Skill 等额外能力。基类默认空实现。
    /// 在 ExecuteAsync 中调用。
    /// </summary>
    protected virtual Task OnChildAgentReadyAsync(Agent childAgent, CancellationToken ct)
        => PreloadSkillIdsAsync(childAgent, ct);

    /// <summary>
    /// 按后端模块 SkillIds 预装 Skill 到子 Agent（默认注入，无需子 Agent 自行 ReadSkill）。
    /// 失败不阻塞委托流程。
    /// </summary>
    private async Task PreloadSkillIdsAsync(Agent childAgent, CancellationToken ct)
    {
        if (Module.SkillIds is not { Length: > 0 } skillIds)
            return;

        foreach (var skillId in skillIds)
        {
            try
            {
                await SkillRegistry.LoadIntoAgentAsync(childAgent, skillId, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[SubAgentBackend] 预装 Skill '{skillId}' 失败: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// 子 Agent 从归档恢复后、ExecuteOnExistingAsync 前的扩展点。
    /// 子类覆写以重建 MCP 连接等运行时资源。基类默认空实现。
    /// 在 ReactivateAsync / RestoreAsync 中调用。
    /// </summary>
    protected virtual Task OnChildAgentRestoredAsync(Agent childAgent, CancellationToken ct)
        => PreloadSkillIdsAsync(childAgent, ct);

    // ═══════════════════════════════════════════
    //  IDelegationBackendSystem 实现
    // ═══════════════════════════════════════════

    /// <summary>
    /// 执行委托——创建子 Agent → 启动流程 → 委托驱动循环 → 读汇报 → 归档 → handle.SetReport。
    /// </summary>
    public async Task ExecuteAsync(DelegationHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        Agent? childAgent = null;
        try
        {
            // 1. 查委托类型定义
            var def = DelegationTypeRegistry.Get(Module.DelegationTypeId)
                ?? throw new InvalidOperationException($"委托类型 '{Module.DelegationTypeId}' 未注册");

            // 2. 格式化委托内容（使用后端模块存储的原始委托 JSON）
            var formattedDelegation = DelegationFormatter.Format(def, Module.DelegationJson);

            // 3. 组装子 Agent 选项
            var roleDefinition = RoleDefinitionRegistry.Get(Module.BoundRoleId)
                ?? throw new InvalidOperationException($"Role '{Module.BoundRoleId}' 未注册");

            // grill 模式检测（V4 自裁定 + 防嵌套死锁：仅 GrillCapableBackendModule 子类可触发 grill）
            // 分离两个关注点：taskGrillEnabled 控制 DocManagerModule 基础设施，grillAlignmentEnabled 控制对齐流程
            bool taskGrillEnabled = Module.CanUseGrill && IsGrillModeEnabled();
            bool grillAlignmentEnabled = taskGrillEnabled && Module.UseGrill;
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
                ? AssembleChildOptionsWithGrill(effectiveRoleDef, def)
                : AssembleChildOptions(effectiveRoleDef, def);
            childAgent = AgentBuilder.Create(childOptions);

            // hook：onChildCreated（子 Agent 创建后）
            RunHook("onChildCreated", childAgent);

            // 记录 ChildAgentId 并同步到父委托管理模块映射
            Module.ChildAgentId = childAgent.Id;
            Owner.DelegationHandler?.UpdateChildIdMapping(childAgent.Id, Module);

            // 4. 注入 DelegationModule 到子 Agent（原 OnChildAgentCreated 代码回调已移除，
            //    hook 机制在资产管理器部分补回）
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken.None);
            Module.LinkedCts = linkedCts;
            var delegationModule = new DelegationModule(Owner.DelegationHandler!, Module.DelegationTypeId, formattedDelegation, linkedCts);
            delegationModule.Register(childAgent);
            childAgent.ContextManager!.RegisterContributor(delegationModule);
            childAgent.ToolRegistry!.RegisterVisibilityContributor(delegationModule);

            // 5b. grill 基础设施：taskGrillEnabled 时注册 DocManagerModule
            //     grill 对齐流程：grillAlignmentEnabled 时额外注册 GrillDelegationModule
            if (taskGrillEnabled)
            {
                // 文档管理基础设施（无论是否走 grill 对齐流程）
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
                    var grillDelegation = new GrillDelegationModule(Module.BoundRoleId);
                    grillDelegation.Register(childAgent);
                    childAgent.ToolRegistry!.RegisterVisibilityContributor(grillDelegation);

                    // 验收触发：grill Implementation 阶段成功类汇报由 SubmitReport 拦截自动触发
                    // （GrillBackendSystem.TryInterceptReportAsync），无显式请求工具。
                    // grill 工具本身已在 AssembleChildOptionsWithGrill 中扫描注册到工具池。
                }

                // ContextPromptModule（Role 白名单含 CONTEXT 工具时注册）
                ContextPromptModule.RegisterIfNeeded(childAgent);
            }

            // 子 agent 完全初始化后请求树刷新，确保树中正确显示子→父归属与 role 名称
            AgentRegistry.RequestTreeRefresh();

            // 委托发起事件（仅初始执行流程触发；唤醒/读档恢复不触发）
            DelegationEvents.RaiseDelegationStarted(Owner.Id, childAgent.Id);

            // ADR 0029：Remerge 配置
            childAgent.Config?.ConfigSystem?.Remerge();

            // 6. 注册上下文贡献者 + 工具可见性（从后端模块到父 Agent）
            Owner.ContextManager!.RegisterContributor(Module);
            Owner.ToolRegistry!.RegisterVisibilityContributor(Module);

            // 6b. virtual hook：子 Agent 就绪（子类可覆写加载 MCP/Skill）
            await OnChildAgentReadyAsync(childAgent, linkedCts.Token).ConfigureAwait(false);

            // hook：onChildReady（启动 RunAsync 前）
            RunHook("onChildReady", childAgent);

            // 6c. 设置超时保护（替代原 linkedCts.CancelAfter）
            DelegationTimeoutProtection.Setup(Module, childAgent, linkedCts, ResolveBackendTimeout());

            // 7. 启动子 Agent 流程
            var flowSystem = childAgent.AgentFlow!.FlowSystem
                ?? throw new InvalidOperationException("子 Agent FlowSystem 未创建");
            var childRunTask = flowSystem.RunAsync(linkedCts.Token);

            // 8. 投递轻量驱动信号启动流程
            // 委托内容由 DelegationModule.Build() 在 goal section 以 User author 注入，
            // 不再经 SubmitUserInput 重复注入到 conversation section（避免 replace 后出现两个不同委托）。
            childAgent.AgentFlow!.SubmitUserInput("请按 Goal 模块中的委托开始执行。");

            // 8b. 启动流程监控（错误空闲走重试+退避，正常空闲走 nag+取消）
            var idleMonitorTask = DelegationFlowMonitor.MonitorAsync(childAgent, Module, linkedCts, linkedCts.Token);

            // 9. 等待子 Agent 退出（RunAsync 在 LinkedCts 取消时自然退出）
            await childRunTask.ConfigureAwait(false);

            // 9a. 清理超时保护资源
            DelegationTimeoutProtection.Cleanup(Module);

            // 9b. 等待监控任务退出
            linkedCts.Cancel();
            try { await idleMonitorTask.ConfigureAwait(false); } catch { }

            // 10. 归档子 Agent（finally 统一销毁）
            ArchiveChild(childAgent, ArchiveReason.ReportSubmitted);

            // hook：onDelegationCompleted（委托完成，读汇报前）
            RunHook("onDelegationCompleted", childAgent, report: CurrentReport());

            // 11. 读汇报 → handle.SetReport（同步写入 Module，确保父 agent 可见）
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
        catch (OperationCanceledException)
        {
            DelegationTimeoutProtection.Cleanup(Module);
            // hook：onDelegationAborted
            RunHook("onDelegationAborted", childAgent, abortReason: "OperationCanceled");
            // R4: 子 agent 中止时销毁其临时 agent（grill 临时父/验收者），幂等
            DestroyChildTempAgents(childAgent);
            if (Module.HasReport)
            {
                ArchiveChild(childAgent, ArchiveReason.ReportSubmitted);
                handle.SetReport(new Report(
                    Module.ReportTypeId ?? "Success",
                    Module.ReportJson ?? "{}"));
            }
            else if (Module.IsUserCancelled)
            {
                // S10：用户手动中断 -> "UserInterrupted" 汇报
                ArchiveChild(childAgent, ArchiveReason.RuntimeInterrupted);
                Module.WriteReport("UserInterrupted",
                    """{"error":"用户中断","summary":"用户手动中断了委托"}""");
                handle.SetReport(new Report("UserInterrupted", Module.ReportJson!));
            }
            else
            {
                ArchiveChild(childAgent, ArchiveReason.RuntimeInterrupted);
                Module.WriteReport("Failure",
                    """{"error":"委托被取消","summary":"委托超时或外部取消"}""");
                handle.SetReport(new Report("Failure", Module.ReportJson!));
            }
        }
        catch (Exception ex)
        {
            DelegationTimeoutProtection.Cleanup(Module);
            // hook：onDelegationAborted
            RunHook("onDelegationAborted", childAgent, abortReason: ex.Message);
            // R4: 子 agent 中止时销毁其临时 agent（grill 临时父/验收者），幂等
            DestroyChildTempAgents(childAgent);
            ArchiveChild(childAgent, ArchiveReason.RuntimeInterrupted);
            var errorJson = System.Text.Json.JsonSerializer.Serialize(new { error = ex.Message, stackTrace = ex.StackTrace, type = ex.GetType().Name, summary = "委托执行异常" });
            Module.WriteReport("Failure", errorJson);
            handle.SetReport(new Report("Failure", errorJson));
        }
        // S1/R1：移除 finally 的 childAgent?.Destroy()。子 agent 归档后保持空闲态在内存，不自动销毁。
        // 显式销毁由桥接层 UI 入口（R8）或父 agent Destroy 递归触发。
    }

    /// <summary>中断委托——取消 LinkedCts（fire-and-forget）。</summary>
    public void Abort()
    {
        try
        {
            Module.LinkedCts?.Cancel();
        }
        catch
        {
            // 吞没取消异常
        }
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

    /// <summary>归档委托——归档子 Agent + 写入 ChildArchiveId。</summary>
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

            // 同步更新 DelegationHandlerModule 的 ChildArchiveId 映射
            if (Owner.DelegationHandler is { } handler && !string.IsNullOrEmpty(archiveId))
                handler.UpdateChildArchiveMapping(archiveId, Module);
        }
        catch
        {
            // 归档失败不阻塞
        }
    }

    /// <summary>
    /// 唤醒——读档重建子 Agent + 注入新委托内容 + 重新执行。
    /// 复用原 DelegationBackendModule（重置汇报字段，创建新句柄）。
    /// </summary>
    public async Task ReactivateAsync(DelegationHandle newHandle, string mode, string? content)
    {
        ArgumentNullException.ThrowIfNull(newHandle);

        if (string.IsNullOrEmpty(Module.ChildArchiveId))
            throw new InvalidOperationException("无子 Agent 存档 ID，无法唤醒");

        // 读档前保存 ChildArchiveId--ResetForReactivate 会清空此字段，必须先读档再重置
        var childArchiveId = Module.ChildArchiveId;

        try
        {
            Agent childAgent;

            // Q8：内存实例权威--AgentRegistry 中存在未销毁的子 agent 时复用内存实例（含用户编辑），跳过读档重建。
            var existingAgent = AgentRegistry.Get(Module.ChildAgentId);
            if (existingAgent is not null && !existingAgent.IsDestroyed)
            {
                childAgent = existingAgent;
            }
            else
            {
                // 读档子 Agent（必须在 ResetForReactivate 之前，否则 ChildArchiveId 被清空 -> Load(null) 失败）
                childAgent = Owner.Archive!.ArchiveSystem!.Load(childArchiveId);
            }

            // 2. 重置汇报字段（读档已完成，ChildArchiveId 可安全清空；后续 ArchiveChild 会重新写入）
            Module.ResetForReactivate();

            // 3. 更新 ChildAgentId
            Module.ChildAgentId = childAgent.Id;
            Owner.DelegationHandler?.UpdateChildIdMapping(childAgent.Id, Module);

            // 4. 获取旧 DelegationModule
            var oldDelegation = childAgent.GetModule<DelegationModule>();
            if (oldDelegation is null)
                throw new InvalidOperationException("存档中无 DelegationModule，无法唤醒");

            // 5. 按模式构造新 DelegationModule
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
                // inject 模式：保留原委托内容
                newDelegation = new DelegationModule(
                    Owner.DelegationHandler!, Module.DelegationTypeId, oldDelegation.FormattedDelegation, newLinkedCts);
            }

            // 6. 替换 DelegationModule
            childAgent.RemoveModule(oldDelegation);
            childAgent.ContextManager!.UnregisterContributor(oldDelegation);
            oldDelegation.LinkedCts.Dispose();

            newDelegation.Register(childAgent);
            childAgent.ContextManager!.RegisterContributor(newDelegation);

            // 7. 设置新 handle
            Module.SetHandle(newHandle);

            // 7b. virtual hook：子 Agent 恢复（子类可覆写重建 MCP 连接）
            await OnChildAgentRestoredAsync(childAgent, newLinkedCts.Token).ConfigureAwait(false);

            // 7c. 设置超时保护（替代原 newLinkedCts.CancelAfter）
            DelegationTimeoutProtection.Setup(Module, childAgent, newLinkedCts, ResolveBackendTimeout());

            // 8. 重新执行（跳过创建子 Agent——子 Agent 已存在）
            await ExecuteOnExistingAsync(newHandle, childAgent, newLinkedCts, mode, content).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var errorJson = System.Text.Json.JsonSerializer.Serialize(new { error = ex.Message, summary = "唤醒失败" });
            Module.WriteReport("Failure", errorJson);
            newHandle.SetReport(new Report("Failure", errorJson));
        }
    }

    /// <summary>读档重建——从存档恢复后端状态 + 重建句柄 + 恢复执行。</summary>
    public async Task RestoreAsync(DelegationHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        if (string.IsNullOrEmpty(Module.ChildArchiveId))
            return; // 无存档，无需恢复

        try
        {
            Agent childAgent;

            // Q8：内存实例权威--AgentRegistry 中存在未销毁的子 agent 时复用内存实例（pending 工具状态保留），跳过读档重建。
            var existingAgent = AgentRegistry.Get(Module.ChildAgentId);
            if (existingAgent is not null && !existingAgent.IsDestroyed)
            {
                childAgent = existingAgent;
            }
            else
            {
                // 读档子 Agent
                var childData = Owner.Archive!.Store.Load(Module.ChildArchiveId);
                if (childData is null)
                    return;

                childAgent = ArchiveSystem.BuildAgentFromArchive(Owner.Archive!.Store, childData, Owner);
            }

            // 更新 ChildAgentId
            Module.ChildAgentId = childAgent.Id;
            Owner.DelegationHandler?.UpdateChildIdMapping(childAgent.Id, Module);

            // 获取 DelegationModule
            var delegationModule = childAgent.GetModule<DelegationModule>();
            if (delegationModule is null)
                return;

            // 创建新 LinkedCts
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken.None);
            Module.LinkedCts = linkedCts;
            delegationModule.ReplaceLinkedCts(linkedCts);

            // 设置新 handle
            Module.SetHandle(handle);

            // 设置超时保护（替代原 linkedCts.CancelAfter）
            DelegationTimeoutProtection.Setup(Module, childAgent, linkedCts, ResolveBackendTimeout());

            // 恢复执行
            _ = Task.Run(async () =>
            {
                try
                {
                    await OnChildAgentRestoredAsync(childAgent, linkedCts.Token).ConfigureAwait(false);
                    await ExecuteOnExistingAsync(handle, childAgent, linkedCts, mode: null, content: null).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    if (!handle.ReportTask.IsCompleted)
                    {
                        var errorJson = System.Text.Json.JsonSerializer.Serialize(new { error = ex.Message, summary = "读档恢复异常" });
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

    /// <summary>在已有子 Agent 上继续执行（唤醒/读档恢复共用）。</summary>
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

            // 唤醒时注入首个信号
            if (mode == "replace")
            {
                // replace 模式：委托内容单一来源为 Goal 模块（新 DelegationModule），
                // 对话历史只留轻量驱动信号，避免完整委托内容重复追加到对话历史。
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
                // R2: RestoreAsync（mode=null）投递恢复信号驱动流程启动，
                // 避免 LayerCompleteSignal 被 _flowState==Idle 检查忽略后子 agent 永久挂起
                childAgent.AgentFlow!.SubmitUserInput("继续执行你的任务。");
            }

            // F3: 唤醒/读档恢复后请求树刷新——子 agent 已开始运行（FlowState=Running），
            // 树立即显示 Active（非流式请求期间无 FlowEvent，不能依赖事件刷新）。
            AgentRegistry.RequestTreeRefresh();

            var idleMonitorTask = DelegationFlowMonitor.MonitorAsync(childAgent, Module, linkedCts, linkedCts.Token);

            await childRunTask.ConfigureAwait(false);

            DelegationTimeoutProtection.Cleanup(Module);

            linkedCts.Cancel();
            try { await idleMonitorTask.ConfigureAwait(false); } catch { }

            ArchiveChild(childAgent, ArchiveReason.ReportSubmitted);

            // hook：onDelegationCompleted（恢复执行完成后）
            RunHook("onDelegationCompleted", childAgent, report: CurrentReport());

            if (Module.HasReport)
            {
                handle.SetReport(new Report(
                    Module.ReportTypeId ?? "Success",
                    Module.ReportJson ?? "{}"));
            }
            else
            {
                Module.WriteReport("Failure",
                    """{"error":"委托未提交汇报"}""");
                handle.SetReport(new Report("Failure", Module.ReportJson!));
            }
        }
        catch (OperationCanceledException)
        {
            DelegationTimeoutProtection.Cleanup(Module);
            // hook：onDelegationAborted
            RunHook("onDelegationAborted", childAgent, abortReason: "OperationCanceled");
            // R4: 子 agent 中止时销毁其临时 agent（grill 临时父/验收者），幂等
            DestroyChildTempAgents(childAgent);
            if (Module.HasReport)
            {
                ArchiveChild(childAgent, ArchiveReason.ReportSubmitted);
                handle.SetReport(new Report(Module.ReportTypeId ?? "Success", Module.ReportJson ?? "{}"));
            }
            else if (Module.IsUserCancelled)
            {
                // S10：用户手动中断 -> "UserInterrupted" 汇报
                ArchiveChild(childAgent, ArchiveReason.RuntimeInterrupted);
                Module.WriteReport("UserInterrupted",
                    """{"error":"用户中断","summary":"用户手动中断了委托"}""");
                handle.SetReport(new Report("UserInterrupted", Module.ReportJson!));
            }
            else
            {
                ArchiveChild(childAgent, ArchiveReason.RuntimeInterrupted);
                Module.WriteReport("Failure",
                    """{"error":"委托被取消"}""");
                handle.SetReport(new Report("Failure", Module.ReportJson!));
            }
        }
        catch (Exception ex)
        {
            DelegationTimeoutProtection.Cleanup(Module);
            // hook：onDelegationAborted
            RunHook("onDelegationAborted", childAgent, abortReason: ex.Message);
            // R4: 子 agent 中止时销毁其临时 agent（grill 临时父/验收者），幂等
            DestroyChildTempAgents(childAgent);
            ArchiveChild(childAgent, ArchiveReason.RuntimeInterrupted);
            var errorJson = System.Text.Json.JsonSerializer.Serialize(new { error = ex.Message, stackTrace = ex.StackTrace, type = ex.GetType().Name });
            Module.WriteReport("Failure", errorJson);
            handle.SetReport(new Report("Failure", errorJson));
        }
        // S1/R1：移除 finally 的 childAgent?.Destroy()。子 agent 归档后保持空闲态在内存。
    }

    /// <summary>归档子 Agent。归档失败不阻塞。</summary>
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
        catch
        {
            // 归档失败不阻塞
        }
    }

    /// <summary>
    /// 销毁子 agent 的临时 agent（grill 临时父/验收者）。
    /// 子 agent 中止时调用（R4），幂等：GrillBackendSystem.Abort 含 null/IsDestroyed 检查。
    /// </summary>
    private static void DestroyChildTempAgents(Agent? child)
    {
        if (child is null || child.IsDestroyed)
            return;
        foreach (var backend in child.GetModules<GrillBackendModule>())
            backend.GetSystem<GrillBackendSystem>()?.Abort();
    }

    /// <summary>组装子 Agent 选项——从 DelegationHandlerSystem 迁移。</summary>
    private AgentOptions AssembleChildOptions(RoleDefinition roleDefinition, DelegationDefinition delegationDefinition)
    {
        var config = new ConfigModule();

        // 委托定义级配置注入为 agent 级特例覆盖（黑板 JSON → ConfigBase 实例）
        if (Module.DelegationConfigs is { } delConfigs)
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
    private AgentOptions AssembleChildOptionsWithGrill(RoleDefinition grillAlignerRole, DelegationDefinition delegationDefinition)
    {
        var config = new ConfigModule();

        // 委托定义级配置注入为 agent 级特例覆盖（黑板 JSON → ConfigBase 实例）
        if (Module.DelegationConfigs is { } delConfigs)
        {
            foreach (var (moduleTypeId, delConfigJson) in delConfigs)
            {
                config.SetAgentOverride(moduleTypeId, ConfigBase.CreateFromJson(moduleTypeId, delConfigJson));
            }
        }

        var role = RoleModule.CreateFrom(grillAlignerRole);
        var instruction = new InstructionModule { InjectionMode = InjectionMode.None }; // grill 对齐阶段不注入指令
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
    /// 判断当前 owner 是否启用 grill 模式。
    /// 经 ConfigSystem 向上搜索 agent 树：本 agent -> 查 TaskConfigModule.EnableGrillMode ->
    /// 无则向上经 DelegationModule.ParentAgentId 递归到根。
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
