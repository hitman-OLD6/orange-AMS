using Orange.Ams.Modules;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// Grill 后端 System--编排对齐阶段临时父创建 + 子/临时父轮流。
/// V2 裁定 a：单临时父跨多轮。首个 AskQuestion 创建临时父，后续复用。
/// AskQuestion 工具直接调用 EnsureTempParent + 信号管理，不经 DelegationBackendFactory。
/// </summary>
public sealed class GrillBackendSystem : SystemBase, IDelegationBackendSystem
{
    private GrillBackendModule Module => (GrillBackendModule)Host;

    public GrillBackendSystem(GrillBackendModule host, Agent owner) : base(host, owner) { }

    // ═══════════════════════════════════════════
    //  临时父管理
    // ═══════════════════════════════════════════

    /// <summary>
    /// 确保临时父存在（V2 裁定 a：单临时父跨多轮）。
    /// 首次调用创建临时父（GrillAnswererRole + GrillAnswererModule + DocManagerModule）。
    /// 后续调用复用已存在的临时父。
    /// </summary>
    /// <param name="childAgent">子 agent（GrillAlignerRole，发起 AskQuestion）。</param>
    /// <param name="grillDelegation">子的 GrillDelegationModule（持 BoundRoleId）。</param>
    internal void EnsureTempParent(Agent childAgent, GrillDelegationModule grillDelegation)
    {
        if (Module.TempParentAgent is not null && !Module.TempParentAgent.IsDestroyed)
            return; // V2：复用已存在的临时父

        // 找父 agent（经子的 DelegationModule.ParentAgentId）
        var dm = childAgent.GetModule<DelegationModule>();
        if (dm is null)
            throw new InvalidOperationException("子 Agent 无 DelegationModule，无法找到父 Agent");

        var parentAgent = AgentRegistry.Get(dm.ParentAgentId)
            ?? throw new InvalidOperationException("父 Agent 不存在");

        // 组装临时父 AgentOptions
        var roleDef = RoleDefinitionRegistry.Get("GrillAnswererRole")
            ?? throw new InvalidOperationException("GrillAnswererRole 未注册");
        var role = RoleModule.CreateFrom(roleDef);
        var config = new ConfigModule();
        var instruction = new InstructionModule { InjectionMode = InjectionMode.GrillSubset }; // 临时父注入裁剪版基础指令
        var contextManager = new ContextManagerModule();
        var conversation = new ConversationModule();
        var aiService = new AiServiceModule(parentAgent.AiService!.Manager);
        var toolRegistry = new ToolRegistryModule();
        toolRegistry.LoadFrameworkTools();
        var delegationHandler = new DelegationHandlerModule();
        var archive = new ArchiveModule(parentAgent.Archive!.Store);
        var agentFlow = new AgentFlowModule();

        var options = new AgentOptions(
            config, role, instruction, contextManager, conversation,
            aiService, toolRegistry, delegationHandler, archive, agentFlow);

        var tempParent = AgentBuilder.Create(options);

        // 深拷贝父 agent 状态（对话历史 + 文件窗口 + 压缩投影 + 委托/汇报上下文），替代浅拷贝
        DeepCopyStateFromParent(parentAgent, tempParent, childAgent.Id);

        // 注入 GrillAnswererModule
        var answerer = new GrillAnswererModule();
        answerer.ChildAgentId = childAgent.Id.ToString();
        answerer.Register(tempParent);
        tempParent.ToolRegistry!.RegisterVisibilityContributor(answerer);
        tempParent.ContextManager!.RegisterContributor(answerer); // D1 历史消息角色标记

        var childDocMgr = childAgent.GetModule<DocManagerModule>();
        if (childDocMgr is not null)
        {
            var docManager = DocManagerModule.CreateForTempParent(childDocMgr);
            docManager.Register(tempParent);
            tempParent.ContextManager!.RegisterContributor(docManager);
        }

        // ContextPromptModule（Role 白名单含 CONTEXT 工具时注册）
        ContextPromptModule.RegisterIfNeeded(tempParent);

        // 存引用到 Module（不归档）
        Module.TempParentAgent = tempParent;

        // 配置合并（与子 agent 创建路径一致，确保 ConfigModule 属性可读）
        tempParent.Config?.ConfigSystem?.Remerge();

        // C6 修复：创建可取消的 CTS 替代 CancellationToken.None
        // 临时父 agent 和监控定时器可通过 DestroyTempParent / Abort 正确取消
        var tempParentCts = new CancellationTokenSource();
        Module.TempParentCts = tempParentCts;

        // 启动临时父 RunAsync（持续运行等待多轮提问，DestroyTempParent 时取消）
        var flowSystem = tempParent.AgentFlow!.FlowSystem
            ?? throw new InvalidOperationException("临时父 FlowSystem 未创建");
        _ = flowSystem.RunAsync(tempParentCts.Token);

        // 启动临时父空闲监控：临时父 FlowIdle 且 CurrentAnswerSignal 未完成时，
        // 连续检测达到阈值后取消信号，避免子 agent AskQuestion 因临时父 LLM 失败后卡死
        _ = MonitorTempParentIdleAsync(tempParent, tempParentCts.Token);
    }

    /// <summary>
    /// 深拷贝父 agent 状态到目标 agent（临时父/验收者）。
    /// 经归档序列化机制（Serialize/Deserialize）实现深拷贝，不走完整 Archive/Load 周期。
    /// 深拷贝范围：ConversationModule（对话历史）+ FileWindowModule（文件窗口）+ CompressionModule（压缩投影）。
    /// RecordPostProcessModule 不深拷贝（Agent 构造自动注册 fresh 实例 + 默认 handler）。
    /// </summary>
    /// <param name="parent">父 agent（状态来源）。</param>
    /// <param name="target">目标 agent（临时父/验收者，已有 fresh 模块空壳）。</param>
    /// <param name="excludeChildAgentId">提问者子 agent 的 Id，其对应的委托后端不被拷贝。</param>
    private static void DeepCopyStateFromParent(Agent parent, Agent target, Guid excludeChildAgentId)
    {
        // 1. ConversationModule 深拷贝（Serialize -> Deserialize，ReadArchive 先 ClearEntries 再重建）
        target.Conversation!.Deserialize(parent.Conversation!.Serialize());

        // 2. FileWindowModule 深拷贝（多实例，逐个序列化/反序列化 + 注册贡献者）
        foreach (var srcWindow in parent.GetModules<FileWindowModule>())
        {
            var json = srcWindow.Serialize();
            var dstWindow = new FileWindowModule();
            dstWindow.Deserialize(json);
            dstWindow.Register(target);
            target.ContextManager!.RegisterContributor(dstWindow);
            target.ToolRegistry!.RegisterVisibilityContributor(dstWindow);
        }

        // 3. CompressionModule 深拷贝（按需注册，父无则跳过；不拷贝 IsActive 运行时开关）
        if (parent.GetModule<CompressionModule>() is { } srcCompression)
        {
            var json = srcCompression.Serialize();
            var dstCompression = new CompressionModule();
            dstCompression.Deserialize(json);
            dstCompression.Register(target);
            target.ContextManager!.RegisterContributor(dstCompression);
        }

        // 4. DelegationBackendModule 深拷贝（展示模式，仅 HasReport=true 且非提问者后端）
        //    HasReport=false 的后端（含提问者后端）不拷贝--Build() 门控自动过滤
        //    提问者后端即使 HasReport=true 也不拷贝（提问上下文已在 ConversationModule 深拷贝中）
        foreach (var srcBackend in parent.GetModules<DelegationBackendModule>())
        {
            if (!srcBackend.HasReport)
                continue;

            if (srcBackend is SubAgentBackendModule sub && sub.ChildAgentId == excludeChildAgentId)
                continue;

            var json = srcBackend.Serialize();
            var dstBackend = (DelegationBackendModule)Activator.CreateInstance(srcBackend.GetType(), nonPublic: true)!;
            dstBackend.IsDisplayMode = true;
            dstBackend.Deserialize(json);
            target.ContextManager!.RegisterContributor(dstBackend);
            target.ToolRegistry!.RegisterVisibilityContributor(dstBackend);
        }

        // 5. DelegationModule 深拷贝（展示模式，父自身也是被委托者时才有）
        if (parent.GetModule<DelegationModule>() is { } srcDelegation)
        {
            var json = srcDelegation.Serialize();
            var dstDelegation = new DelegationModule();
            dstDelegation.IsDisplayMode = true;
            dstDelegation.Deserialize(json);
            dstDelegation.Register(target);
            target.ContextManager!.RegisterContributor(dstDelegation);
            target.ToolRegistry!.RegisterVisibilityContributor(dstDelegation);
        }
    }

    /// <summary>销毁临时父（SwitchToImplementation 或子退出后调用）。</summary>
    internal void DestroyTempParent()
    {
        // C6 修复：取消临时父的 CTS
        Module.TempParentCts?.Cancel();
        Module.TempParentCts?.Dispose();
        Module.TempParentCts = null;

        if (Module.TempParentAgent is { } temp && !temp.IsDestroyed)
        {
            temp.Destroy();
        }
        Module.TempParentAgent = null;
    }

    /// <summary>
    /// 监控临时父空闲状态：当 CurrentAnswerSignal 未完成且临时父 FlowIdle 时，
    /// 首次空闲注入 nag 提醒（要求调用工具），连续空闲达到阈值后取消信号。
    /// 补偿临时父无 DelegationFlowMonitor 的缺陷--临时父 LLM 空回复或失败后 FlowIdle 但未调用 AnswerComplete。
    /// </summary>
    private async Task MonitorTempParentIdleAsync(Agent tempParent, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        var consecutiveIdle = 0;
        const int nagThreshold = 1;   // 首次空闲 -> 注入 nag 提醒
        const int maxConsecutive = 3; // 3 次连续空闲（9s）-> 取消信号

        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (tempParent.IsDestroyed) break;

                var signal = Module.CurrentAnswerSignal;
                if (signal is null || signal.Task.IsCompleted)
                {
                    consecutiveIdle = 0;
                    continue;
                }

                var flowSys = tempParent.AgentFlow?.FlowSystem;
                if (flowSys is null || !flowSys.IsFlowIdle)
                {
                    consecutiveIdle = 0;
                    continue;
                }

                consecutiveIdle++;

                if (consecutiveIdle == nagThreshold)
                {
                    // 首次空闲：注入 nag 提醒，要求调用工具
                    tempParent.AgentFlow!.PostSignal(new UserInputSignal(
                        "你已空闲但未调用 AnswerComplete。每次回复必须包含工具调用：编辑需求文档后调用 AnswerComplete 解除子 agent 阻塞。" +
                        "不要回复纯文本。"));
                }
                else if (consecutiveIdle >= maxConsecutive)
                {
                    // 阈值耗尽：取消信号，解除子 agent 阻塞
                    signal.TrySetCanceled();
                    Module.CurrentAnswerSignal = null;
                    consecutiveIdle = 0;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[GrillBackendSystem] MonitorTempParentIdleAsync 异常退出: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // ═══════════════════════════════════════════
    //  验收者管理（镜像临时父管理，差异在 Role/Module/工具集）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 确保验收者存在（每轮独立克隆，不复用）。
    /// 每次汇报拦截创建新的验收者（GrillReviewerRole + GrillReviewerModule + DocManagerModule）。
    /// 残留保护：若存在未销毁的旧验收者（异常路径泄漏），先销毁再创建，避免 agent 空转。
    /// </summary>
    /// <param name="childAgent">子 agent（BoundRoleId，调用 SubmitReport）。</param>
    /// <param name="grillDelegation">子的 GrillDelegationModule（持 BoundRoleId）。</param>
    internal void EnsureReviewer(Agent childAgent, GrillDelegationModule grillDelegation)
    {
        // 残留保护：先销毁旧验收者（若存在），保证每轮独立克隆、无空转
        if (Module.ReviewerAgent is not null)
            DestroyReviewer();

        // 找父 agent（经子的 DelegationModule.ParentAgentId）
        var dm = childAgent.GetModule<DelegationModule>();
        if (dm is null)
            throw new InvalidOperationException("子 Agent 无 DelegationModule，无法找到父 Agent");

        var parentAgent = AgentRegistry.Get(dm.ParentAgentId)
            ?? throw new InvalidOperationException("父 Agent 不存在");

        // 组装验收者 AgentOptions
        var roleDef = RoleDefinitionRegistry.Get("GrillReviewerRole")
            ?? throw new InvalidOperationException("GrillReviewerRole 未注册");
        var role = RoleModule.CreateFrom(roleDef);
        var config = new ConfigModule();
        var instruction = new InstructionModule { InjectionMode = InjectionMode.GrillSubset }; // 验收者注入裁剪版基础指令
        var contextManager = new ContextManagerModule();
        var conversation = new ConversationModule();
        var aiService = new AiServiceModule(parentAgent.AiService!.Manager);
        var toolRegistry = new ToolRegistryModule();
        toolRegistry.LoadFrameworkTools();
        var delegationHandler = new DelegationHandlerModule();
        var archive = new ArchiveModule(parentAgent.Archive!.Store);
        var agentFlow = new AgentFlowModule();

        var options = new AgentOptions(
            config, role, instruction, contextManager, conversation,
            aiService, toolRegistry, delegationHandler, archive, agentFlow);

        var reviewer = AgentBuilder.Create(options);

        // 深拷贝父 agent 状态（对话历史 + 文件窗口 + 压缩投影 + 委托/汇报上下文），替代浅拷贝
        DeepCopyStateFromParent(parentAgent, reviewer, childAgent.Id);

        // 注入 GrillReviewerModule
        var reviewerModule = new GrillReviewerModule();
        reviewerModule.ChildAgentId = childAgent.Id.ToString();
        reviewerModule.DelegationTypeId = dm.DelegationTypeId;
        reviewerModule.Register(reviewer);
        reviewer.ToolRegistry!.RegisterVisibilityContributor(reviewerModule);
        reviewer.ContextManager!.RegisterContributor(reviewerModule); // D1 历史消息角色标记

        var childDocMgr = childAgent.GetModule<DocManagerModule>();
        if (childDocMgr is not null)
        {
            var docManager = DocManagerModule.CreateForTempParent(childDocMgr);
            docManager.Register(reviewer);
            reviewer.ContextManager!.RegisterContributor(docManager);
        }

        // ContextPromptModule（Role 白名单含 CONTEXT 工具时注册）
        ContextPromptModule.RegisterIfNeeded(reviewer);

        // 存引用到 Module（不归档）
        Module.ReviewerAgent = reviewer;

        // 配置合并
        reviewer.Config?.ConfigSystem?.Remerge();

        // 创建可取消的 CTS
        var reviewerCts = new CancellationTokenSource();
        Module.ReviewerCts = reviewerCts;

        // 启动验收者 RunAsync（持续运行等待多轮验收，DestroyReviewer 时取消）
        var flowSystem = reviewer.AgentFlow!.FlowSystem
            ?? throw new InvalidOperationException("验收者 FlowSystem 未创建");
        _ = flowSystem.RunAsync(reviewerCts.Token);

        // 启动验收者空闲监控
        _ = MonitorReviewerIdleAsync(reviewer, reviewerCts.Token);
    }

    /// <summary>销毁验收者（RejectWithFeedback / 验收通过 / 超时善后 / Abort / 模块销毁时调用）。</summary>
    internal void DestroyReviewer()
    {
        Module.ReviewerCts?.Cancel();
        Module.ReviewerCts?.Dispose();
        Module.ReviewerCts = null;

        if (Module.ReviewerAgent is { } reviewer && !reviewer.IsDestroyed)
        {
            reviewer.Destroy();
        }
        Module.ReviewerAgent = null;
    }

    /// <summary>
    /// 监控验收者空闲状态：当 CurrentReviewSignal 未完成且验收者 FlowIdle 时，
    /// 首次空闲注入 nag 提醒（要求调用工具），nag 后重置计数器给验收者充足响应时间，
    /// 再次连续空闲达到阈值后取消信号。
    /// </summary>
    private async Task MonitorReviewerIdleAsync(Agent reviewer, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        var consecutiveIdle = 0;
        var nagged = false; // 是否已注入 nag 提醒

        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (reviewer.IsDestroyed) break;

                var signal = Module.CurrentReviewSignal;
                if (signal is null || signal.Task.IsCompleted)
                {
                    consecutiveIdle = 0;
                    nagged = false;
                    continue;
                }

                var flowSys = reviewer.AgentFlow?.FlowSystem;
                if (flowSys is null || !flowSys.IsFlowIdle)
                {
                    consecutiveIdle = 0;
                    continue;
                }

                consecutiveIdle++;

                // 首次空闲：注入 nag 提醒，重置计数器给验收者充足响应时间
                if (!nagged)
                {
                    reviewer.AgentFlow!.PostSignal(new UserInputSignal(
                        "你已空闲但未做出验收判定。每次回复必须包含工具调用：" +
                        "审查通过则调 AcceptAndReport（先调 GetDelegationSchema 获取格式），" +
                        "审查不通过则调 RejectWithFeedback。不要回复纯文本。"));
                    nagged = true;
                    consecutiveIdle = 0; // 重置，给验收者时间响应 nag
                    continue;
                }

                // nag 后再次连续空闲 3 次（9s）-> 取消信号
                if (consecutiveIdle >= 3)
                {
                    signal.TrySetCanceled();
                    Module.CurrentReviewSignal = null;
                    consecutiveIdle = 0;
                    nagged = false;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[GrillBackendSystem] MonitorReviewerIdleAsync 异常退出: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // ═══════════════════════════════════════════
    //  汇报拦截（grill 验收触发）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 拦截子 agent 提交的汇报并触发验收。
    /// grill Implementation 阶段 SubmitReport 工具调用（成功类汇报）。
    /// 流程：轮次门控 → EnsureReviewer（每轮独立克隆）→ 暂存 PendingReport → 注入验收者 →
    /// 投递审查请求 → await 验收信号。
    /// 验收通过（AcceptAndReport 原样确认）→ 验收者写汇报 + Cancel 子 agent；
    /// 验收驳回（RejectWithFeedback）→ 反馈返回子 agent（作为 SubmitReport 的 ToolResult 内容）。
    /// </summary>
    /// <param name="childAgent">子 agent（BoundRoleId，调用 SubmitReport）。</param>
    /// <param name="grillDelegation">子的 GrillDelegationModule（持 ReviewRoundCount）。</param>
    /// <param name="reportTypeId">子 agent 提交的汇报类型。</param>
    /// <param name="reportJson">子 agent 提交的汇报 JSON。</param>
    /// <param name="ct">工具取消令牌。</param>
    internal async Task<ReviewInterceptionResult> TryInterceptReportAsync(
        Agent childAgent, GrillDelegationModule grillDelegation,
        string reportTypeId, string reportJson, CancellationToken ct)
    {
        // 1. 轮次门控：递增计数器，超过上限直接提交 Failure
        grillDelegation.ReviewRoundCount++;
        if (grillDelegation.ReviewRoundCount > GrillDelegationModule.MaxReviewRounds)
        {
            var dm = childAgent.GetModule<DelegationModule>();
            if (dm is not null)
            {
                var parentHandler = dm.ParentDelegationHandler;
                DelegationBackendModule? backendModule = null;
                if (parentHandler is not null)
                    backendModule = parentHandler.FindByChildAgentId(childAgent.Id);

                if (backendModule is not null)
                {
                    var failureJson = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        error = "review_round_limit",
                        summary = "验收未通过，达到最大轮次",
                        maxRounds = GrillDelegationModule.MaxReviewRounds
                    });
                    backendModule.WriteReport("Failure", failureJson);
                    dm.LinkedCts.Cancel();
                }
            }
            return ReviewInterceptionResult.RoundLimitReached;
        }

        // 2. 确保验收者存在（每轮独立克隆，不复用）
        EnsureReviewer(childAgent, grillDelegation);

        var reviewer = Module.ReviewerAgent
            ?? throw new InvalidOperationException("验收者创建失败");

        // 3. 暂存 PendingReport（验收者 AcceptAndReport 原样确认用）
        Module.PendingReportTypeId = reportTypeId;
        Module.PendingReportJson = reportJson;

        // 4. 注入 PendingReport + 信号到验收者的 GrillReviewerModule
        var reviewerModule = reviewer.GetModule<GrillReviewerModule>();
        if (reviewerModule is null)
            return ReviewInterceptionResult.Error("验收者无 GrillReviewerModule");

        reviewerModule.PendingReportTypeId = reportTypeId;
        reviewerModule.PendingReportJson = reportJson;
        reviewerModule.ChildAgentId = childAgent.Id.ToString();

        var signal = new TaskCompletionSource<ReviewResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Module.CurrentReviewSignal = signal;
        reviewerModule.ReviewSignal = signal;

        // 5. 投递审查请求（用 PostSignal 绕过 SubmitUserInput 的 IsFlowIdle 守卫）
        var delegationModule = childAgent.GetModule<DelegationModule>();
        var delegationTypeId = delegationModule?.DelegationTypeId ?? "";
        var delegationId = delegationModule?.ParentDelegationHandler?.FindByChildAgentId(childAgent.Id)?.DelegationId ?? "";
        reviewer.AgentFlow!.PostSignal(new UserInputSignal(
            $"子 agent 已通过 SubmitReport 提交委托汇报，请审查其汇报内容与完成产物并决定确认（AcceptAndReport）或驳回（RejectWithFeedback）。\n" +
            $"当前验收轮次：{grillDelegation.ReviewRoundCount}/{GrillDelegationModule.MaxReviewRounds}。\n" +
            $"委托 ID：{delegationId}（委托类型 {delegationTypeId}）。\n" +
            $"子 agent 提交的汇报类型：{reportTypeId}，汇报全文见上下文的 review-input 区域。\n" +
            $"确认即原样采纳子 agent 的汇报，请先验证汇报内容真实性（对照完成产物核实）并核对汇报格式（汇报类型与全文见 review-input 区域）合规。"));

        // 6. await 验收信号（内部 12 分钟超时，独立于 ToolExecutionSystem 超时）
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(12));
        using var reg = timeoutCts.Token.Register(() => signal.TrySetCanceled());
        try
        {
            var result = await signal.Task.ConfigureAwait(false);

            // Rejected：反馈返回给子 agent（作为 SubmitReport 的 ToolResult 内容）
            if (!result.Accepted)
                return ReviewInterceptionResult.Rejected(result.Feedback ?? "");

            // Accepted：验收者已原样确认汇报并提交 + Cancel LinkedCts，子 agent 即将终止
            return ReviewInterceptionResult.Accepted;
        }
        catch (OperationCanceledException)
        {
            // 超时善后：清理信号 + 销毁验收者（若仍存在）
            try
            {
                Module.CurrentReviewSignal = null;
                reviewerModule.ReviewSignal = null;
                if (Module.ReviewerAgent is not null && !Module.ReviewerAgent.IsDestroyed)
                    DestroyReviewer();
            }
            catch
            {
                // 清理异常不阻塞返回
            }
            return ReviewInterceptionResult.TimedOut;
        }
    }

    // ═══════════════════════════════════════════
    //  IDelegationBackendSystem 实现（框架契约）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 执行委托--GrillBackend 不走传统 ExecuteAsync 流程。
    /// AskQuestion 工具直接调用 EnsureTempParent + 信号管理。
    /// SubmitReport 拦截（TryInterceptReportAsync）直接调用 EnsureReviewer + 信号管理。
    /// N-12：占位返回 CompletedTask 会产生"假句柄"（工厂创建后调用方误以为委托在运行）——
    /// 显式拒绝，防止经 DelegationBackendFactory 误用此契约。
    /// </summary>
    public Task ExecuteAsync(DelegationHandle handle)
    {
        throw new NotSupportedException(
            "GrillBackend 不执行传统委托流程：AskQuestion/SubmitReport 经信号机制驱动，禁止经 ExecuteAsync 创建委托句柄。");
    }

    /// <summary>中断--销毁临时父+验收者 + 取消所有信号。</summary>
    public void Abort()
    {
        Module.CurrentAnswerSignal?.TrySetCanceled();
        DestroyTempParent();
        Module.CurrentReviewSignal?.TrySetCanceled();
        DestroyReviewer();
    }

    /// <summary>归档--空操作（临时父和验收者不归档）。</summary>
    public void Archive()
    {
    }

    /// <summary>唤醒--grill 不支持唤醒。</summary>
    public Task ReactivateAsync(DelegationHandle newHandle, string mode, string? content)
    {
        throw new NotSupportedException("GrillBackend 不支持唤醒");
    }

    /// <summary>
    /// 读档恢复--重建配对信号。
    /// Phase=Alignment 标记重新 grill（临时父下次 AskQuestion 重建）。
    /// Phase=Implementation 无需临时父，验收者下次 SubmitReport 拦截时重建。
    /// </summary>
    public Task RestoreAsync(DelegationHandle handle)
    {
        Module.TempParentAgent = null;
        Module.CurrentAnswerSignal = null;
        Module.ReviewerAgent = null;
        Module.CurrentReviewSignal = null;
        return Task.CompletedTask;
    }
}

/// <summary>
/// 汇报拦截结果--SubmitReport 工具根据 Outcome 构造返回。
/// Accepted=true 时验收者已原样确认汇报并提交（子 agent 被 Cancel）。
/// Rejected 时 Feedback 携带驳回原因+修改建议。
/// </summary>
public sealed record ReviewInterceptionResult(InterceptionOutcome Outcome, string? Feedback = null)
{
    public static ReviewInterceptionResult Accepted => new(InterceptionOutcome.Accepted);
    public static ReviewInterceptionResult Rejected(string feedback) => new(InterceptionOutcome.Rejected, feedback);
    public static ReviewInterceptionResult RoundLimitReached => new(InterceptionOutcome.RoundLimitReached);
    public static ReviewInterceptionResult TimedOut => new(InterceptionOutcome.TimedOut);
    public static ReviewInterceptionResult Error(string message) => new(InterceptionOutcome.Error, message);
}

/// <summary>汇报拦截结果分类。</summary>
public enum InterceptionOutcome
{
    /// <summary>验收通过--验收者已原样确认汇报并提交，子 agent 被 Cancel 终止。</summary>
    Accepted,

    /// <summary>验收驳回--Feedback 为驳回原因+修改建议。</summary>
    Rejected,

    /// <summary>达到最大验收轮次--已直接提交 Failure 汇报。</summary>
    RoundLimitReached,

    /// <summary>验收超时--验收者未在时限内判定，验收者已销毁。</summary>
    TimedOut,

    /// <summary>拦截过程异常--Feedback 为错误信息。</summary>
    Error,
}
