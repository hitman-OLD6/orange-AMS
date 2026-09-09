using Orange.Ams.Handles;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 主 agent 间委托的 grill 编排模块——挂所有主 agent（普通模块，S1 统一注册）。
/// 编排两阶段（[主 agent 间委托的 grill](../../CONTEXT-grill.md)，模型乙，2026-08-24 裁定）：
/// <list type="bullet">
/// <item>对齐：临时父（委托者克隆，惰性双源）创建 + 接收方主 agent 本体 AskQuestion 信号 + CompleteAlignment 客观守门写槽销毁临时父。</item>
/// <item>验收：SubmitReport 拦截（grill 槽成功类汇报）-> 异步克隆受审汇报者 + 验收方（委托者克隆）-> 质询-答辩信号 -> 决策工具路由/反馈 + 销毁双克隆 + 轮次上限 + 空闲监控。</item>
/// </list>
/// 运行时状态（临时父/双克隆引用、PendingReport、轮次计数）<b>不归档</b>——临时 agent 崩溃即丢，读档后按槽状态重建（未对齐槽可重新对齐、验收中重新提交触发）。
/// </summary>
public sealed class MainAgentGrillModule : ModuleBase
{
    // ═══════════════════════════════════════════
    //  对齐阶段运行时状态（不归档）
    // ═══════════════════════════════════════════

    /// <summary>临时父（委托者克隆 + GrillAnswererRole），单实例跨多轮。</summary>
    internal Agent? TempParentAgent;
    internal CancellationTokenSource? TempParentCts;

    /// <summary>配对信号（B 本体 AskQuestion await；临时父 AnswerComplete 解除）。</summary>
    internal TaskCompletionSource<bool>? CurrentAnswerSignal;

    /// <summary>临时父绑定的对齐槽 delegationId（严重 #2 修复：多 grill 槽时校验归属，切换槽即重建临时父，避免复用错误委托者克隆）。</summary>
    private string? _tempParentDelegationId;

    /// <summary>对齐轮次计数（每次 AskQuestion 递增；对齐完成/新对齐启动时重置）。</summary>
    private int _alignmentRoundCount;

    /// <summary>对齐轮次上限（对称 GrillDelegationModule.MaxGrillRounds）。</summary>
    private const int MaxAlignmentRounds = 20;

    // ═══════════════════════════════════════════
    //  验收阶段运行时状态（不归档，S5）
    // ═══════════════════════════════════════════

    /// <summary>验收方（委托者克隆 + DelegationReviewerRole）。</summary>
    internal Agent? ReviewerAgent;
    internal CancellationTokenSource? ReviewerCts;

    /// <summary>受审汇报者（汇报者克隆 + GrillDefenderRole）。</summary>
    internal Agent? DefendingAgent;
    internal CancellationTokenSource? DefenderCts;

    internal string? PendingReportTypeId;
    internal string? PendingReportJson;
    internal string? PendingDelegationId;
    internal int ReviewRoundCount;

    /// <summary>当前验收轮次归属的委托 Id（跨委托检测用：delegationId 变化即归零轮次，避免跨委托累计误判超限）。</summary>
    private string? _reviewRoundDelegationId;

    // ═══════════════════════════════════════════
    //  对齐阶段
    // ═══════════════════════════════════════════

    /// <summary>
    /// 对齐启动（投递服务在 useGrill 委托受理时调用）：仅重置对齐轮次计数。
    /// 对齐上下文（委托者/归属槽）不再单实例存储——AskQuestion/CompleteAlignment 从"当前未对齐 grill 槽"动态解析
    /// （槽持 ParentAgentId/FormattedDelegation），避免多委托并发串扰（E1）与读档后上下文丢失（E3）。
    /// 临时父惰性创建于首个 AskQuestion（I2 惰性双源）。
    /// </summary>
    internal void StartAlignment()
    {
        _alignmentRoundCount = 0; // 新对齐启动，重置轮次计数
    }

    /// <summary>查找当前对齐中的委托槽：第一个未完成、UseGrill、需求文档未产出的槽。无则 null。</summary>
    private DelegationSlot? FindActiveAlignmentSlot()
    {
        var dm = Owner?.GetModule<DelegationModule>();
        return dm?.GetSlots().FirstOrDefault(s => !s.HasReport && s.UseGrill && s.RequirementDocPath is null);
    }

    /// <summary>解析对齐槽：指定 delegationId 则精确定位；否则取第一个未对齐 grill 槽（严重 #2 修复：支持指定槽）。</summary>
    private DelegationSlot? ResolveAlignmentSlot(string? delegationId)
    {
        var dm = Owner?.GetModule<DelegationModule>();
        if (dm is null)
            return null;
        if (!string.IsNullOrEmpty(delegationId))
        {
            var slot = dm.FindSlot(delegationId);
            // 状态校验（review 第二轮轻微 #9）：精确定位后校验槽确为未对齐 grill 槽，防绕过可见性门控操作已对齐/非 grill/已汇报槽
            if (slot is { UseGrill: true, HasReport: false } && slot.RequirementDocPath is null)
                return slot;
            return null;
        }
        return FindActiveAlignmentSlot();
    }

    /// <summary>
    /// 确保临时父存在（惰性双源克隆，I2 裁定 a）。
    /// 委托者 A 活跃 -> 运行时克隆；A 不活跃 -> 从归档重建 A' 再克隆；归档永久删除 -> 抛异常（对齐失败降级）。
    /// </summary>
    internal void EnsureTempParent(Guid plannerId, string delegationId)
    {
        // 键控复用（严重 #2 修复）：临时父绑定的槽与当前对齐槽不一致时先销毁再重建，
        // 避免 B 持多个未对齐 grill 槽时复用错误委托者的克隆（答错人、写错文档）。
        if (TempParentAgent is not null && !TempParentAgent.IsDestroyed)
        {
            if (_tempParentDelegationId == delegationId)
                return;
            DestroyTempParent();
        }

        var owner = Owner ?? throw new InvalidOperationException("MainAgentGrillModule 未挂到主 agent");

        // 双源克隆源（try/finally 包裹：review 第二轮一般 #3，异常路径也不泄漏归档重建体 A'）
        Agent source = null!;
        bool sourceIsRebuilt = false;
        try
        {
            var activeSource = AgentRegistry.Get(plannerId);
        if (activeSource is not null && !activeSource.IsDestroyed)
        {
            source = activeSource;
        }
        else
        {
            source = RebuildPlannerFromArchive(owner, plannerId)
                ?? throw new InvalidOperationException("委托者不活跃且无法从归档重建（归档可能已删除），无法进行 grill 对齐。可跳过对齐直接执行。");
            sourceIsRebuilt = true;
        }

        // 组装临时父（GrillAnswererRole 空壳）
        var roleDef = RoleDefinitionRegistry.Get("GrillAnswererRole")
            ?? throw new InvalidOperationException("GrillAnswererRole 未注册");
        var role = RoleModule.CreateFrom(roleDef);
        var config = new ConfigModule();
        var instruction = new InstructionModule { InjectionMode = InjectionMode.GrillSubset };
        var contextManager = new ContextManagerModule();
        var conversation = new ConversationModule();
        var aiService = new AiServiceModule(source.AiService!.Manager);
        var toolRegistry = new ToolRegistryModule();
        toolRegistry.LoadFrameworkTools();
        var delegationHandler = new DelegationHandlerModule();
        var archive = new ArchiveModule(source.Archive!.Store);
        var agentFlow = new AgentFlowModule();

        var options = new AgentOptions(
            config, role, instruction, contextManager, conversation,
            aiService, toolRegistry, delegationHandler, archive, agentFlow);

        var tempParent = AgentBuilder.Create(options);

        // 深拷贝委托者状态（对话历史 + 文件窗口 + 压缩投影）
        GrillBackendSystem.DeepCopyStateFromParent(source, tempParent, Guid.Empty, includeDelegationContext: false);

        // 注入 GrillAnswererModule
        var answerer = new GrillAnswererModule { ChildAgentId = owner.Id.ToString() };
        answerer.Register(tempParent);
        tempParent.ContextManager!.RegisterContributor(answerer);

        // DocManagerModule：需求文档落点 .ams-docs/{targetMainAgentId}/{delegationId}/（复用 per-delegation 落点）
        var workspaceRoot = owner.Config?.WorkspaceRoot ?? "";
        if (!string.IsNullOrEmpty(workspaceRoot))
        {
            var docManager = DocManagerModule.CreateForManagerDelegation(workspaceRoot, owner.Id.ToString(), delegationId);
            docManager.Register(tempParent);
            tempParent.ContextManager!.RegisterContributor(docManager);
        }

        ContextPromptModule.RegisterIfNeeded(tempParent);

        // 临时父句柄经 B 的 AT 申请（纳入句柄树）
        var tempParentHandle = owner.AgentTask!.CreateTempAgentHandle(
            owner.MainHandle!, tempParent.Id, TempAgentCloneKind.TempParent);
        tempParentHandle.SetTargetAgent(tempParent);
        tempParent.AgentTask = owner.AgentTask;
        tempParent.MainHandle = tempParentHandle;

        tempParent.Config?.ConfigSystem?.Remerge();

        var cts = new CancellationTokenSource();
        TempParentCts = cts;

        tempParentHandle.Initialize(cts.Token);
        _ = tempParent.AgentFlow!.RunAsync(tempParentHandle);

        _ = MonitorTempParentIdleAsync(tempParent, cts.Token);

        AgentRegistry.RequestTreeRefresh();

        // 全部初始化成功后挂字段（避免句柄申请/启动途中抛异常留下半初始化临时父被复用，中等 #5 修复）
        TempParentAgent = tempParent;
        _tempParentDelegationId = delegationId;
        }
        finally
        {
            // 临时重建的 A' 无论成功/失败都销毁（review 第二轮一般 #3 修复：异常路径不泄漏归档重建体）
            if (sourceIsRebuilt)
                source.Destroy();
        }
    }

    /// <summary>从归档重建委托者 A'（供克隆源）。无归档返回 null。plannerId 为委托者 Id（对齐阶段=AlignerPlannerId，验收阶段=槽 ParentAgentId）。</summary>
    private Agent? RebuildPlannerFromArchive(Agent owner, Guid plannerId)
    {
        var store = owner.Archive?.Store;
        if (store is null)
            return null;
        var index = store.LoadIndex();
        var entry = index?.MainAgents.FirstOrDefault(e => e.AgentId == plannerId);
        if (entry is null || string.IsNullOrEmpty(entry.LatestArchiveId))
            return null;
        var data = store.Load(entry.LatestArchiveId);
        if (data is null)
            return null;
        // skipHandleMetadata=true：跨 AT 克隆源重建，避免把委托者（A）存档的句柄元数据恢复到 B 的 ArchiveManager（Minor 修复）
        return ArchiveSystem.BuildAgentFromArchive(store, data, toolSourceAgent: owner, skipHandleMetadata: true);
    }

    /// <summary>
    /// B 本体提问（AskQuestion 主 agent 分支调用）：信号配对 -> 投递提问到临时父 -> await 回答。
    /// </summary>
    internal async Task<ToolResult> AskQuestionAsync(string question, string? delegationId, string toolCallId, CancellationToken ct)
    {
        var owner = Owner ?? throw new InvalidOperationException("MainAgentGrillModule 未挂到主 agent");
        try
        {
            // 从"当前未对齐 grill 槽"解析对齐上下文（委托者 Id + 归属槽），避免单实例字段并发串扰（E1）+ 读档丢失（E3）
            var alignmentSlot = ResolveAlignmentSlot(delegationId)
                ?? throw new InvalidOperationException("无未对齐的 grill 委托槽，无法提问");
            EnsureTempParent(alignmentSlot.ParentAgentId, alignmentSlot.DelegationId);
            var tempParent = TempParentAgent
                ?? throw new InvalidOperationException("临时父创建失败");

            // 轮次门控（review 修复：对齐无上限会导致 B 无限提问不收敛）
            _alignmentRoundCount++;
            if (_alignmentRoundCount > MaxAlignmentRounds)
            {
                CompleteAlignment(enforceGate: false, delegationId: alignmentSlot.DelegationId); // 超限强制完成对齐（跳过守门，指定归属槽，review 第二轮严重 #2 修复）
                return ToolResult.Success(toolCallId,
                    $$"""{"forced_complete":true,"reason":"grill_round_limit","max_rounds":{{MaxAlignmentRounds}}}""");
            }

            var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            CurrentAnswerSignal = signal;

            var answerer = tempParent.GetModule<GrillAnswererModule>()
                ?? throw new InvalidOperationException("临时父无 GrillAnswererModule");
            answerer.AnswerSignal = signal;
            answerer.ChildAgentId = owner.Id.ToString();

            tempParent.AgentFlow!.SubmitSystemInput(question);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMinutes(12));
            using var reg = timeoutCts.Token.Register(() => signal.TrySetCanceled());
            try
            {
                await signal.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    CurrentAnswerSignal = null;
                    answerer.AnswerSignal = null;
                    DestroyTempParent();
                }
                catch { /* 清理异常不阻塞返回 */ }
                return ToolResult.Error(toolCallId,
                    "AskQuestion 超时：临时父未在时限内调用 AnswerComplete。临时父已销毁，请重新提问。");
            }

            // 成功路径：仅清模块级 CurrentAnswerSignal（监控循环据此停止 nag）。
            // 保留临时父的 AnswerSignal 已完成态——WaitHandlesStep 依赖它让临时父回 WaitInput；
            // 清空会使其落入收尾轮空转（D2 门控强制重试循环）。新提问会覆盖该信号，残留无害。
            CurrentAnswerSignal = null;

            return ToolResult.Success(toolCallId, """{"answered":true}""");
        }
        catch (Exception ex)
        {
            // 信号清理 + 临时父销毁（review 第二轮一般 #5 修复）：SubmitSystemInput 抛异常时信号可能已赋值但未 await，
            // 与超时路径对称——销毁临时父，避免"被提问但无人等待"的半死临时父悬挂。
            CurrentAnswerSignal = null;
            if (TempParentAgent?.GetModule<GrillAnswererModule>() is { } ans)
                ans.AnswerSignal = null;
            try { DestroyTempParent(); } catch { /* 清理失败不阻塞返回 */ }
            return ToolResult.Error(toolCallId, ex.Message);
        }
    }

    /// <summary>
    /// 对齐完成（CompleteAlignment 主 agent 分支调用）：客观守门（需求文档非空）-> 写槽 RequirementDocPath -> 销毁临时父。
    /// </summary>
    internal void CompleteAlignment(bool enforceGate = true, string? delegationId = null)
    {
        var owner = Owner ?? throw new InvalidOperationException("MainAgentGrillModule 未挂到主 agent");
        var tempParent = TempParentAgent ?? throw new InvalidOperationException("无临时父，无法完成对齐");

        var docManager = tempParent.GetModule<DocManagerModule>()
            ?? throw new InvalidOperationException("临时父无 DocManagerModule");

        // 客观守门：需求文档非空
        if (enforceGate && !docManager.IsDocumentNonEmpty(tempParent.Id.ToString()))
            throw new InvalidOperationException("无法完成对齐：需求文档为空。请先完成对齐，确保临时父已写入需求文档。");

        // 写槽 RequirementDocPath（供 B 后续注入需求文档位置提示）
        var requirementDocPath = docManager.GetDocumentPath(tempParent.Id.ToString());
        var slot = ResolveAlignmentSlot(delegationId)
            ?? throw new InvalidOperationException("未找到对齐中的委托槽");
        slot.RequirementDocPath = requirementDocPath;

        // 工具缓存失效：RequirementDocPath 写槽后 AskQuestion/CompleteAlignment 应隐藏（review 修复）
        owner.ToolRegistry?.RegistrySystem?.InvalidateVisibleToolsCache();

        // 销毁临时父
        DestroyTempParent();

        _alignmentRoundCount = 0;
    }

    /// <summary>
    /// 跳过对齐（严重 #4 修复）：委托者不可达（归档永久删除、无法克隆临时父）时，
    /// 把指定槽降级为非 grill（UseGrill=false），直接执行、完成汇报走非 grill 直接路由（不验收）。
    /// 销毁临时父（若存在）+ 隐藏对齐工具 + 注入提示 B 直接执行。
    /// </summary>
    internal void SkipAlignment(string? delegationId = null)
    {
        var owner = Owner ?? throw new InvalidOperationException("MainAgentGrillModule 未挂到主 agent");
        var slot = ResolveAlignmentSlot(delegationId)
            ?? throw new InvalidOperationException("无未对齐的 grill 委托槽，无法跳过对齐");

        slot.MarkAlignmentSkipped(); // UseGrill=false：对齐工具隐藏 + SubmitReport 走非 grill 直接路由
        DestroyTempParent();
        _alignmentRoundCount = 0;
        owner.ToolRegistry?.RegistrySystem?.InvalidateVisibleToolsCache();

        owner.AgentFlow!.SubmitSystemInput(
            "委托者不可达（归档已删除），已跳过 grill 对齐。请直接执行该委托，完成后调用 SubmitReport 提交汇报。");
    }

    /// <summary>销毁临时父（对齐完成/中止/模块销毁时调用）。</summary>
    internal void DestroyTempParent()
    {
        TempParentCts?.Cancel();
        TempParentCts?.Dispose();
        TempParentCts = null;

        if (TempParentAgent is { } temp && !temp.IsDestroyed)
            temp.Destroy();
        TempParentAgent = null;
        CurrentAnswerSignal = null;
        _tempParentDelegationId = null;
    }

    /// <summary>监控临时父空闲状态（临时父 FlowIdle 且信号未完成时 nag，连续空闲超时取消信号）。</summary>
    private async Task MonitorTempParentIdleAsync(Agent tempParent, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        var consecutiveIdle = 0;
        var nagged = false;
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (tempParent.IsDestroyed) break;

                var signal = CurrentAnswerSignal;
                if (signal is null || signal.Task.IsCompleted)
                {
                    consecutiveIdle = 0;
                    nagged = false;
                    continue;
                }

                if (tempParent.AgentFlow?.FlowSystem is not { } flowSys || !flowSys.IsFlowIdle)
                {
                    consecutiveIdle = 0;
                    continue;
                }

                consecutiveIdle++;
                if (!nagged)
                {
                    tempParent.AgentFlow!.SubmitSystemInput(
                        "你已空闲但未调用 AnswerComplete。每次回复必须包含工具调用：编辑需求文档后调用 AnswerComplete 解除提问阻塞。不要回复纯文本。");
                    nagged = true;
                    consecutiveIdle = 0;
                    continue;
                }

                if (consecutiveIdle >= 3)
                {
                    signal.TrySetCanceled();
                    CurrentAnswerSignal = null;
                    consecutiveIdle = 0;
                    nagged = false;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[MainAgentGrillModule] MonitorTempParentIdleAsync 异常退出: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // ═══════════════════════════════════════════
    //  验收阶段（S5，异步双克隆质询-答辩）
    // ═══════════════════════════════════════════

    /// <summary>验收轮次上限（沿用 MaxReviewRounds=5）。</summary>
    internal const int MaxReviewRounds = 5;

    /// <summary>
    /// 异步验收拦截（SubmitReport 主 agent grill 分支调用）：暂存汇报 -> 克隆 B'（受审汇报者）+ A''（验收方）-> 注入审查请求。
    /// fire-and-forget 语义：SubmitReport 立即返回 pending，本方法在后台编排。
    /// </summary>
    internal void InterceptReportAsync(Guid plannerId, string? delegationId, string reportTypeId, string reportJson)
    {
        var owner = Owner ?? throw new InvalidOperationException("MainAgentGrillModule 未挂到主 agent");

        // 跨委托重置（Major 修复）：delegationId 变化 = 另一个委托的验收，归零轮次（避免驳回后转投他委托被误判超限）
        if (delegationId != _reviewRoundDelegationId)
        {
            ReviewRoundCount = 0;
            _reviewRoundDelegationId = delegationId;
        }

        // 轮次门控：超限直接提交 Failure + 路由
        ReviewRoundCount++;
        if (ReviewRoundCount > MaxReviewRounds)
        {
            var failJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                error = "review_round_limit",
                summary = "验收未通过，达到最大轮次",
                maxRounds = MaxReviewRounds,
            });
            var dm = owner.GetModule<DelegationModule>();
            var slotId = delegationId ?? "";
            dm?.WriteReport("Failure", failJson, delegationId);
            var slot = dm?.FindSlot(slotId);
            if (slot is not null && slot.ParentAgentId != Guid.Empty)
                MainAgentReportRouter.Deliver(slot.ParentAgentId, slotId, "Failure", failJson, owner.Role?.RoleId);
            ReviewRoundCount = 0; // 超限 = 本委托验收终止，归零供下一委托从 0 计（E2）
            _reviewRoundDelegationId = null;
            // 清残留（上一轮验收对若尚未被监控清理，避免状态泄漏）
            ClearPending();
            DestroyReviewer();
            DestroyDefender();
            return;
        }

        // 暂存 PendingReport
        PendingReportTypeId = reportTypeId;
        PendingReportJson = reportJson;
        PendingDelegationId = delegationId;

        // 慢编排（深拷贝 B' + 克隆 A''）放后台真正异步（Major 修复）：SubmitReport 工具调用立即返回 pending，
        // 不阻塞在 EnsureDefender 的 DeepCopyStateFromParent 同步深拷贝上；异常在后台兜底回滚，状态不泄漏。
        _ = Task.Run(() =>
        {
            try
            {
                EnsureDefender();
                EnsureReviewer(plannerId, delegationId);

                var reviewer = ReviewerAgent ?? throw new InvalidOperationException("验收方创建失败");

                reviewer.AgentFlow!.SubmitSystemInput(
                    "目标主 agent 已通过 SubmitReport 提交委托汇报，请审查其汇报内容与完成产物并决定确认（AcceptDelegationReport）或驳回（RejectDelegationFeedback）。\n" +
                    $"归属委托 ID：{delegationId ?? "(单委托)"}。\n" +
                    "在场有一位受审汇报者（目标主 agent 的克隆），对汇报中模糊或存疑处可经 AskQuestion 向其质询澄清。\n" +
                    "请对照需求文档验收标准逐项核对 + 验证汇报真实性 + 对完成产物做代码 review。");
            }
            catch (Exception ex)
            {
                // 回滚：清 Pending + 销毁双克隆 + 回退轮次，通知 B 重新提交（避免状态泄漏 + 静默失败）
                ClearPending();
                DestroyReviewer();
                DestroyDefender();
                ReviewRoundCount = Math.Max(0, ReviewRoundCount - 1);
                try
                {
                    owner.AgentFlow!.SubmitSystemInput(
                        $"验收编排失败：{ex.Message}。请重新调用 SubmitReport 提交汇报。");
                }
                catch { /* 通知失败不阻塞 */ }
            }
        });
    }

    /// <summary>克隆受审汇报者 B'（目标主 agent 状态克隆 + GrillDefenderRole + GrillAnswererModule）。</summary>
    internal void EnsureDefender()
    {
        if (DefendingAgent is not null)
            DestroyDefender();

        var owner = Owner ?? throw new InvalidOperationException("MainAgentGrillModule 未挂到主 agent");

        var roleDef = RoleDefinitionRegistry.Get("GrillDefenderRole")
            ?? throw new InvalidOperationException("GrillDefenderRole 未注册");
        var role = RoleModule.CreateFrom(roleDef);
        var config = new ConfigModule();
        var instruction = new InstructionModule { InjectionMode = InjectionMode.GrillSubset };
        var contextManager = new ContextManagerModule();
        var conversation = new ConversationModule();
        var aiService = new AiServiceModule(owner.AiService!.Manager);
        var toolRegistry = new ToolRegistryModule();
        toolRegistry.LoadFrameworkTools();
        var delegationHandler = new DelegationHandlerModule();
        var archive = new ArchiveModule(owner.Archive!.Store);
        var agentFlow = new AgentFlowModule();

        var options = new AgentOptions(
            config, role, instruction, contextManager, conversation,
            aiService, toolRegistry, delegationHandler, archive, agentFlow);

        var defender = AgentBuilder.Create(options);

        // 深拷贝目标主 agent 状态（答辩需要其上下文；异步编排内，不阻塞 SubmitReport 返回）
        GrillBackendSystem.DeepCopyStateFromParent(owner, defender, Guid.Empty, includeDelegationContext: false);

        // GrillAnswererModule（持 AnswerSignal 供 AnswerComplete 读 + 历史角色标记）
        var answerer = new GrillAnswererModule { ChildAgentId = owner.Id.ToString() };
        answerer.Register(defender);
        defender.ContextManager!.RegisterContributor(answerer);

        // DocManagerModule（需求文档落点 .ams-docs/{targetMainAgentId}/{delegationId}/，供受审汇报者读需求文档答辩，review 修复）
        var workspaceRoot = owner.Config?.WorkspaceRoot ?? "";
        if (!string.IsNullOrEmpty(workspaceRoot) && !string.IsNullOrEmpty(PendingDelegationId))
        {
            var docManager = DocManagerModule.CreateForManagerDelegation(workspaceRoot, owner.Id.ToString(), PendingDelegationId);
            docManager.Register(defender);
            defender.ContextManager!.RegisterContributor(docManager);
        }

        DefendingAgent = defender;

        // 受审汇报者与验收方同用 TempAgentCloneKind.Reviewer 分类（句柄 ID 格式 temp-Reviewer:{id}）；
        // 二者均为验收阶段临时克隆体，复用该分类有意为之，诊断/树快照不区分（Minor 说明）。
        var defenderHandle = owner.AgentTask!.CreateTempAgentHandle(
            owner.MainHandle!, defender.Id, TempAgentCloneKind.Reviewer);
        defenderHandle.SetTargetAgent(defender);
        defender.AgentTask = owner.AgentTask;
        defender.MainHandle = defenderHandle;

        defender.Config?.ConfigSystem?.Remerge();

        var cts = new CancellationTokenSource();
        DefenderCts = cts;

        defenderHandle.Initialize(cts.Token);
        _ = defender.AgentFlow!.RunAsync(defenderHandle);

        AgentRegistry.RequestTreeRefresh();
    }

    /// <summary>克隆验收方 A''（委托者克隆，DelegationReviewerRole + ReviewerContextModule + GrillReviewerModule 注入 review-input）。</summary>
    internal void EnsureReviewer(Guid plannerId, string? delegationId)
    {
        if (ReviewerAgent is not null)
            DestroyReviewer();

        var owner = Owner ?? throw new InvalidOperationException("MainAgentGrillModule 未挂到主 agent");

        // 双源克隆源（与对齐阶段 EnsureTempParent 对称，review 修复）：委托者活跃 -> 运行时克隆；不活跃 -> 从归档重建 A''（用后销毁）
        Agent source = null!;
        bool sourceIsRebuilt = false;
        try
        {
        var activePlanner = AgentRegistry.Get(plannerId);
        if (activePlanner is not null && !activePlanner.IsDestroyed)
        {
            source = activePlanner;
        }
        else
        {
            source = RebuildPlannerFromArchive(owner, plannerId)
                ?? throw new InvalidOperationException($"委托者 '{plannerId}' 不活跃且无法从归档重建，无法创建验收方");
            sourceIsRebuilt = true;
        }

        var roleDef = RoleDefinitionRegistry.Get("DelegationReviewerRole")
            ?? throw new InvalidOperationException("DelegationReviewerRole 未注册");
        var role = RoleModule.CreateFrom(roleDef);
        var config = new ConfigModule();
        var instruction = new InstructionModule { InjectionMode = InjectionMode.GrillSubset };
        var contextManager = new ContextManagerModule();
        var conversation = new ConversationModule();
        var aiService = new AiServiceModule(source.AiService!.Manager);
        var toolRegistry = new ToolRegistryModule();
        toolRegistry.LoadFrameworkTools();
        var delegationHandler = new DelegationHandlerModule();
        var archive = new ArchiveModule(source.Archive!.Store);
        var agentFlow = new AgentFlowModule();

        var options = new AgentOptions(
            config, role, instruction, contextManager, conversation,
            aiService, toolRegistry, delegationHandler, archive, agentFlow);

        var reviewer = AgentBuilder.Create(options);

        // 验收方不深拷贝委托者（S13 教训：审查依据 = 需求文档 + 汇报 + 产物，委托者对话历史与验收无关，深拷贝是纯开销）

        // ReviewerContextModule（定位目标主 agent）
        var reviewerContext = new ReviewerContextModule { TargetMainAgentId = owner.Id };
        reviewerContext.Register(reviewer);

        // GrillReviewerModule（注入 review-input：汇报全文审查输入 + 历史角色标记）
        var reviewerModule = new GrillReviewerModule
        {
            ChildAgentId = owner.Id.ToString(),
            DelegationTypeId = null,
            PendingReportTypeId = PendingReportTypeId,
            PendingReportJson = PendingReportJson,
        };
        reviewerModule.Register(reviewer);
        reviewer.ContextManager!.RegisterContributor(reviewerModule);

        // DocManagerModule（需求文档落点 .ams-docs/{targetMainAgentId}/{delegationId}/）
        var workspaceRoot = owner.Config?.WorkspaceRoot ?? "";
        if (!string.IsNullOrEmpty(workspaceRoot) && !string.IsNullOrEmpty(delegationId))
        {
            var docManager = DocManagerModule.CreateForManagerDelegation(workspaceRoot, owner.Id.ToString(), delegationId);
            docManager.Register(reviewer);
            reviewer.ContextManager!.RegisterContributor(docManager);
        }

        ContextPromptModule.RegisterIfNeeded(reviewer);

        ReviewerAgent = reviewer;

        var reviewerHandle = owner.AgentTask!.CreateTempAgentHandle(
            owner.MainHandle!, reviewer.Id, TempAgentCloneKind.Reviewer);
        reviewerHandle.SetTargetAgent(reviewer);
        reviewer.AgentTask = owner.AgentTask;
        reviewer.MainHandle = reviewerHandle;

        reviewer.Config?.ConfigSystem?.Remerge();

        var cts = new CancellationTokenSource();
        ReviewerCts = cts;

        reviewerHandle.Initialize(cts.Token);
        _ = reviewer.AgentFlow!.RunAsync(reviewerHandle);

        _ = MonitorReviewerIdleAsync(reviewer, cts.Token);

        AgentRegistry.RequestTreeRefresh();
        }
        finally
        {
            // 临时重建的委托者 A'' 无论成功/失败都销毁（review 第二轮一般 #3 修复：异常路径不泄漏归档重建体）
            if (sourceIsRebuilt)
                source.Destroy();
        }
    }

    /// <summary>验收方质询受审汇报者（AskQuestion 验收方分支调用）：信号配对 -> 注入问题到 B' -> await 答辩。
    /// questionerId 为提问方（验收方 A''）Id——answerer.ChildAgentId 语义为"提问者"，质询场景提问者是 A'' 而非 B（review 第二轮轻微 #6 修复）。</summary>
    internal async Task<ToolResult> AskDefenderQuestionAsync(string question, Guid questionerId, string toolCallId, CancellationToken ct)
    {
        var owner = Owner ?? throw new InvalidOperationException("MainAgentGrillModule 未挂到主 agent");
        try
        {
            var defender = DefendingAgent
                ?? throw new InvalidOperationException("无受审汇报者（验收已结束或未创建）");

            var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var answerer = defender.GetModule<GrillAnswererModule>()
                ?? throw new InvalidOperationException("受审汇报者无 GrillAnswererModule");
            answerer.AnswerSignal = signal;
            answerer.ChildAgentId = questionerId.ToString();

            defender.AgentFlow!.SubmitSystemInput(question);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMinutes(12));
            using var reg = timeoutCts.Token.Register(() => signal.TrySetCanceled());
            try
            {
                await signal.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    answerer.AnswerSignal = null;
                    DestroyDefender(); // 答辩超时销毁半死受审汇报者（#11 修复），验收方重新质询或直接判定
                }
                catch { }
                return ToolResult.Error(toolCallId,
                    "AskQuestion 超时：受审汇报者未在时限内调用 AnswerComplete，已销毁。请重新质询或直接判定。");
            }

            // 成功路径：保留受审汇报者的 AnswerSignal 已完成态（WaitHandlesStep 依赖它回 WaitInput，同对齐阶段）。
            // 新质询会覆盖该信号，残留无害。

            return ToolResult.Success(toolCallId, """{"answered":true}""");
        }
        catch (Exception ex)
        {
            // 信号清理 + 受审汇报者销毁（review 第二轮一般 #5 修复）：SubmitSystemInput 抛异常时信号可能已赋值，
            // 与超时路径对称——销毁受审汇报者，避免半死答辩体悬挂。
            if (DefendingAgent?.GetModule<GrillAnswererModule>() is { } ans)
                ans.AnswerSignal = null;
            try { DestroyDefender(); } catch { /* 清理失败不阻塞返回 */ }
            return ToolResult.Error(toolCallId, ex.Message);
        }
    }

    /// <summary>验收确认（AcceptDelegationReport 调用）：写槽汇报 + 路由回委托者 + 销毁双克隆。</summary>
    internal void AcceptReport()
    {
        // 幂等保护：Pending 已清空（重复调用/验收已结束）时拒绝，防止重复写槽+重复路由（#12 修复）
        if (PendingDelegationId is null)
            throw new InvalidOperationException("无待验收的汇报（PendingReport 缺失），请勿重复调用验收决策");
        var owner = Owner ?? throw new InvalidOperationException("MainAgentGrillModule 未挂到主 agent");
        var delegationId = PendingDelegationId ?? "";
        var reportTypeId = PendingReportTypeId ?? "Success";
        var reportJson = PendingReportJson ?? "{}";

        var dm = owner.GetModule<DelegationModule>()
            ?? throw new InvalidOperationException("主 agent 无 DelegationModule");
        dm.WriteReport(reportTypeId, reportJson, PendingDelegationId);

        // 跨 AT 路由（I8）：写发起方元数据 + 唤醒发起方
        var slot = dm.FindSlot(delegationId);
        if (slot is not null && slot.ParentAgentId != Guid.Empty)
            MainAgentReportRouter.Deliver(slot.ParentAgentId, delegationId, reportTypeId, reportJson, owner.Role?.RoleId);

        ClearPending();
        DestroyReviewer();
        DestroyDefender();
        ReviewRoundCount = 0; // 验收轮次按委托归零（E2：跨委托累计会导致新委托第一轮就被误判超限）

        // 通知 B 槽完成（R5：确认 -> 通知 B 槽完成；对齐驳回路径的反馈注入，确认路径此前不对称）
        try
        {
            owner.AgentFlow!.SubmitSystemInput($"委托 {delegationId} 验收已通过，汇报已路由回委托者，本槽已完成。");
        }
        catch { /* 通知失败不阻塞 */ }
    }

    /// <summary>验收驳回（RejectDelegationFeedback 调用）：反馈异步注入目标主 agent + 销毁双克隆。</summary>
    internal void RejectReport(string feedback)
    {
        // 幂等保护：Pending 已清空（重复调用/验收已结束）时拒绝，防止重复注入反馈（#12 修复）
        if (PendingDelegationId is null)
            throw new InvalidOperationException("无待验收的汇报（PendingReport 缺失），请勿重复调用验收决策");
        var owner = Owner ?? throw new InvalidOperationException("MainAgentGrillModule 未挂到主 agent");

        ClearPending();
        DestroyReviewer();
        DestroyDefender();

        owner.AgentFlow!.SubmitSystemInput(
            $"委托验收未通过，驳回反馈：\n{feedback}\n请根据反馈修改后重新调用 SubmitReport 提交汇报。");
    }

    /// <summary>验收方空闲监控（异步验收版）：FlowIdle 且未判定时 nag，连续空闲超时销毁避免空转。</summary>
    private async Task MonitorReviewerIdleAsync(Agent reviewer, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        var consecutiveIdle = 0;
        var nagged = false;
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (reviewer.IsDestroyed) break;

                var flowSys = reviewer.AgentFlow?.FlowSystem;
                if (flowSys is null || !flowSys.IsFlowIdle)
                {
                    consecutiveIdle = 0;
                    continue;
                }

                consecutiveIdle++;
                if (!nagged)
                {
                    reviewer.AgentFlow!.SubmitSystemInput(
                        "你已空闲但未做出验收判定。每次回复必须包含工具调用：" +
                        "审查通过则调 AcceptDelegationReport，不通过则调 RejectDelegationFeedback，可调 AskQuestion 质询受审汇报者。不要回复纯文本。");
                    nagged = true;
                    consecutiveIdle = 0;
                    continue;
                }

                if (consecutiveIdle >= 3)
                {
                    // 空闲超时销毁验收方 + 受审汇报者 + 清 Pending
                    DestroyReviewer();
                    DestroyDefender();
                    ClearPending();
                    // 通知 B 验收已超时终止、可重新提交（避免 B 停在"已提交待验收"认知里静默挂起）
                    try
                    {
                        Owner!.AgentFlow!.SubmitSystemInput(
                            "验收已超时终止（验收方未在时限内判定）。请重新调用 SubmitReport 提交汇报。");
                    }
                    catch { /* 通知失败不阻塞 */ }
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[MainAgentGrillModule] MonitorReviewerIdleAsync 异常退出: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void ClearPending()
    {
        PendingReportTypeId = null;
        PendingReportJson = null;
        PendingDelegationId = null;
    }

    /// <summary>指定委托是否处于验收中（SubmitReport 已拦截、待验收方判定）。供 SubmitReport 防重复提交。</summary>
    internal bool IsReviewing(string? delegationId)
        => PendingDelegationId is not null && PendingDelegationId == delegationId;

    /// <summary>
    /// 是否有任何委托正在验收中（PendingDelegationId 非空）。供 SubmitReport 串行化验收——
    /// 模块级 Pending/ReviewerAgent/DefendingAgent 均为单例，一次只承载一个验收；多槽并发提交会互相覆盖（review 第二轮严重 #1 修复）。
    /// </summary>
    internal bool IsReviewingAny() => PendingDelegationId is not null;

    /// <summary>中止——销毁临时父 + 验收双克隆。</summary>
    internal void Abort()
    {
        DestroyTempParent();
        DestroyDefender();
        DestroyReviewer();

        PendingReportTypeId = null;
        PendingReportJson = null;
        PendingDelegationId = null;
    }

    internal void DestroyReviewer()
    {
        ReviewerCts?.Cancel();
        ReviewerCts?.Dispose();
        ReviewerCts = null;
        if (ReviewerAgent is { } r && !r.IsDestroyed)
            r.Destroy();
        ReviewerAgent = null;
    }

    internal void DestroyDefender()
    {
        DefenderCts?.Cancel();
        DefenderCts?.Dispose();
        DefenderCts = null;
        if (DefendingAgent is { } d && !d.IsDestroyed)
            d.Destroy();
        DefendingAgent = null;
    }

    /// <inheritdoc />
    protected internal override void OnDestroy()
    {
        Abort();
        base.OnDestroy();
    }
}

/// <summary>
/// 主 agent 委托 grill 验收方上下文模块——验收方 A'' 持有，记录目标主 agent Id 与归属委托 Id
/// （供 AskQuestion 质询定位 B 的 MainAgentGrillModule、AcceptDelegationReport/RejectDelegationFeedback 定位目标）。
/// 运行时不归档。
/// </summary>
public sealed class ReviewerContextModule : ModuleBase
{
    /// <summary>目标主 agent Id（B）。</summary>
    public Guid TargetMainAgentId { get; set; }
}
