using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks.Dataflow;

using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Handles;
using Orange.Ams.Serialization;
using Orange.Ams.Steps;
using Orange.Ams.Systems;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// Agent 流程模块——核心模块，步骤机模型下的流程载体（QI2 裁定）。
/// 步骤配置表与当前步骤引用由附着 System（RunFlowSystem 执行者）持有，本模块持有数据与门户。
/// ADR 0026 信号驱动流程已由步骤机取代（需求见 grill/步骤机模型/）。
/// </summary>
public sealed class AgentFlowModule : CoreModuleBase
{
    // ===== Dataflow 广播（保留：FlowEvent 输出契约不变）=====

    // C5 修复：BroadcastBlock 使用 identity 克隆（FlowEvent 均为不可变引用类型）。
    private BroadcastBlock<FlowEvent> _eventBlock = new(null);

    /// <summary>投递流程事件（同程序集内 RunFlowSystem/步骤访问）。</summary>
    internal void PostFlowEvent(FlowEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);
        _eventBlock.Post(evt);
    }

    /// <summary>事件广播源（供桥接 System 建立 LinkTo 链接）。</summary>
    internal ISourceBlock<FlowEvent> EventBlock => _eventBlock;

    // ===== 共享状态槽（步骤间数据传递，Q4c/QI9a）=====

    /// <summary>本轮请求对象（BuildContextStep 构建，RequestStep 消费）。</summary>
    internal AiRequest? CurrentAiRequest { get; set; }

    /// <summary>本轮请求上下文（BuildContextStep 构建，RequestStep 消费）。</summary>
    internal AiRequestContext? CurrentAiRequestContext { get; set; }

    /// <summary>本轮回复（RequestStep 写入，ParseStep 消费）。</summary>
    internal AiResponse? CurrentAiResponse { get; set; }

    /// <summary>本轮上下文估算 token 量（BuildContextStep 估算，UI 统计读取）。null 表示尚无请求。</summary>
    internal int? CurrentContextTokenEstimate { get; set; }

    /// <summary>ParseStep 实例引用（供外部输入到达时重置主 agent 空回复 nag 退避计数，Q5 裁定 b）。</summary>
    internal ParseStep? ParseStepInstance { get; private set; }

    /// <summary>
    /// 最近一次唤醒输入是否为真实用户输入（Q5 修正，2026-08-24）——
    /// 用户输入唤醒后的纯文本回复是「回复用户」（正常，不 nag）；系统输入（nag/新委托）唤醒后的纯文本回复才是「偷懒」（nag）。
    /// 避免主 agent 持未完成委托槽时因正常回复用户被误判为偷懒，陷入 nag 空转、延迟汇报注入。
    /// </summary>
    internal bool LastInputWasUser { get; private set; }

    // ===== 活跃句柄名单（tool/agent 分开存，Q5c-2/R6）=====

    /// <summary>本轮产生的 tool 句柄（ParseStep 工具分支登记，WaitHandlesStep 等待）。</summary>
    private readonly List<ToolCallHandle> _activeToolHandles = new();

    /// <summary>本轮产生的 agent 句柄（P4 委托登记，WaitHandlesStep 按主/子分流等待）。P3 恒空。</summary>
    private readonly List<AgentHandle> _activeAgentHandles = new();

    /// <summary>活跃 tool 句柄（只读快照）。</summary>
    internal IReadOnlyList<ToolCallHandle> ActiveToolHandles => _activeToolHandles;

    /// <summary>活跃 agent 句柄（只读快照）。</summary>
    internal IReadOnlyList<AgentHandle> ActiveAgentHandles => _activeAgentHandles;

    /// <summary>登记 tool 句柄（ParseStep 工具分支调用）。</summary>
    internal void RegisterActiveToolHandle(ToolCallHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        _activeToolHandles.Add(handle);
    }

    /// <summary>登记 agent 句柄（P4 委托使用）。</summary>
    internal void RegisterActiveAgentHandle(AgentHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        _activeAgentHandles.Add(handle);
    }

    /// <summary>
    /// 移除本轮已完成的句柄（QI15a：WaitHandlesStep 等完后调用）。
    /// tool 已 WhenAll 全完成（等价全清）；agent 只移除已完成的，未完成保留供后续挂起步骤唤醒
    /// （下一轮 WaitHandlesStep WhenAny / WaitInputStep 空闲态 WhenAny）。
    /// </summary>
    internal void PruneCompletedHandles()
    {
        _activeToolHandles.RemoveAll(h => h.Completion.IsCompleted);
        _activeAgentHandles.RemoveAll(h => h.Completion.IsCompleted);
    }

    // ===== 句柄化运行入口（Q1/QB7-a）=====

    /// <summary>
    /// 运行 Agent 主循环（句柄化入口）——经句柄 ct 转发 RunFlowSystem.RunAsync。
    /// 根 agent 句柄由宿主持有、不入任何管理器（句柄树根，Q10b）。
    /// 双层初始化阶段 2：Initialize + OnStart（状态 → Running）。
    /// 维护句柄 Running↔Suspended（QB6：FlowIdleEvent → Suspend；其他流程事件 → Resume）。
    /// </summary>
    /// <param name="handle">Agent 句柄（宿主创建并持有；委托场景由后端 ExecuteAsync 内部启动，不走本入口）。</param>
    public async Task RunAsync(AgentHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        // I4：句柄运行主体注入——根句柄（TargetAgent 未设）由宿主经 RunAsync 注入主 agent；
        // 委托句柄已在申请时设 TargetAgent（子 agent），此处不覆盖。
        if (handle.TargetAgent is null)
            handle.SetTargetAgent(Owner);

        // 双层初始化阶段 2（QB7/S7）：流程激活，状态 → Running。
        if (handle.State == HandleState.Uninitialized)
            handle.Initialize();
        if (handle.State == HandleState.Initialized)
            handle.OnStart();

        // 阶段6（QI33=a）：委托超时自持启动——子 agent 有 DelegationModule 且 Timeout>0 时，
        // 预注册休眠态 ReportExtractionModule + 启动委托超时 Timer（超时触发没收 + 宽限期）。
        // 根/非委托 agent（无 DelegationModule 或 Timeout=0）不启动。
        StartDelegationTimeoutIfNeeded();

        _activeHandle = handle; // S3/IQ3a：运行期间暴露当前句柄
        var flowStateSink = CreateFlowStateSink(handle);
        using var link = _eventBlock.LinkTo(flowStateSink);
        try
        {
            await FlowSystem!.RunAsync(handle.CancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _activeHandle = null;
            flowStateSink.Complete();
            StopDelegationTimeoutTimer();
            handle.DisposeInternal();
        }
    }

    /// <summary>委托超时 Timer（阶段6：句柄超时上移核心流程，QI33=a）。委托启动时自持计时。</summary>
    private Timer? _delegationTimeoutTimer;

    /// <summary>
    /// 委托超时自持启动（QI33=a）——子 agent 有 DelegationModule 且 Timeout&gt;0 时预注册 + 启动计时。
    /// </summary>
    private void StartDelegationTimeoutIfNeeded()
    {
        if (Owner is null) return;
        var delegation = Owner.GetModule<DelegationModule>();
        if (delegation is null || delegation.Timeout <= TimeSpan.Zero)
            return;

        // R1 预注册：休眠态 ReportExtractionModule 须在首轮 LLM 请求前被 IRequestCancellationTokenContributor 收集，
        // 超时没收激活时 Cancel 才能打断 in-flight 请求。
        ReportExtractionModule.EnsureReportExtractionModule(Owner);

        _delegationTimeoutTimer?.Dispose();
        _delegationTimeoutTimer = new Timer(
            _ => OnDelegationTimeout(), null, delegation.Timeout, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// 委托超时触发（线程池线程）——幂等检查 HasReport 后没收 + 启动宽限期。
    /// 宽限期生命周期归 ReportExtractionModule（QI34=a）。
    /// </summary>
    private void OnDelegationTimeout()
    {
        if (Owner is null) return;
        var delegation = Owner.GetModule<DelegationModule>();
        if (delegation is null || delegation.HasReport)
            return; // 幂等：已有汇报（子 agent 已自主提交）→ 不没收

        // 没收：激活汇报提取模块（工具没收 + 提示注入 + 取消当前请求 CT）
        var extraction = Owner.GetModule<ReportExtractionModule>()
            ?? ReportExtractionModule.EnsureReportExtractionModule(Owner);
        extraction.Activate();

        // 启动宽限期（宽限期到期由 ReportExtractionModule 构造超时汇报 + 递交）
        extraction.StartGracePeriod();
    }

    /// <summary>停止委托超时 Timer（RunAsync finally 清理）。幂等。</summary>
    private void StopDelegationTimeoutTimer()
    {
        _delegationTimeoutTimer?.Dispose();
        _delegationTimeoutTimer = null;
    }

    /// <summary>当前运行句柄（S3/IQ3a）——RunAsync 运行期间持有。</summary>
    internal AgentHandle? ActiveHandle => _activeHandle;

    private AgentHandle? _activeHandle;

    /// <summary>
    /// 句柄空闲态联动（QB6）：FlowIdleEvent → Suspend（agent 空闲等待驱动）；
    /// 其他 FlowEvent（请求开始等）→ Resume（回到运行）。
    /// </summary>
    private static ActionBlock<FlowEvent> CreateFlowStateSink(AgentHandle handle)
    {
        return new ActionBlock<FlowEvent>(evt =>
        {
            if (evt is FlowIdleEvent)
            {
                if (handle.State == HandleState.Running)
                    handle.Suspend();
            }
            else if (handle.State == HandleState.Suspended)
            {
                handle.Resume();
            }
        });
    }

    // ===== 公开输入门户 =====

    /// <summary>
    /// 提交用户输入——反腐蚀层入口。
    /// 步骤判定（QI6b）：当前步骤是 WaitInputStep 才接受（set TCS 转接），否则早退（不投递、不污染）。
    /// </summary>
    public void SubmitUserInput(string content)
    {
        if (Owner?.IsDestroyed == true)
            throw new ObjectDisposedException(nameof(Agent));

        // 步骤判定：当前步骤是 WaitInputStep 才接受
        if (FlowSystem?.CurrentStep is WaitInputStep waitStep)
            waitStep.TryAcceptInput(content);
        else if (FlowSystem?.CurrentStep is null && _pendingStartupInput is null)
            _pendingStartupInput = content; // 启动窗口暂存

        // LPP 热重启：通知阶段管理模块（如果存在）检查是否需要重置循环计数器
        Owner?.GetModule<PhaseManagementModule>()?.NotifyUserInput();

        // 主 agent 间委托：外部输入（用户消息）到达时重置空回复 nag 退避计数（Q5 裁定 b）。
        // 系统注入（nag/新委托）走 SubmitSystemInput，不在此重置（nag 若自重置将永不退避）。
        ParseStepInstance?.ResetIdleNudge();
        LastInputWasUser = true;
    }

    /// <summary>
    /// 系统注入输入——grill 提问/审查请求/nag 等系统驱动的输入（QI21=a）。
    /// 与 SubmitUserInput 区别：忙碌时不拒绝，暂存到 _pendingSystemInput，回 WaitInputStep 时冲洗。
    /// 不触发 NotifyUserInput（系统注入非真实用户输入，不应触发 LPP 热重启）。
    /// </summary>
    internal void SubmitSystemInput(string content)
    {
        if (Owner?.IsDestroyed == true)
            throw new ObjectDisposedException(nameof(Agent));

        LastInputWasUser = false;

        // 步骤判定：当前步骤是 WaitInputStep 则直接注入；否则忙碌暂存（系统注入不丢）
        if (FlowSystem?.CurrentStep is WaitInputStep waitStep)
            waitStep.TryAcceptInput(content);
        else
            _pendingSystemInput = content;
    }

    /// <summary>
    /// 静默重试请求——驱动 agent 重新发起 API 请求但不写对话历史。
    /// 阶段6：消费方为 RunFlowSystem（错误退避重试收编，QI36b）与 AgentHandle.Restore（读档恢复闭环）。
    /// </summary>
    public void RequestRetry()
    {
        if (Owner?.IsDestroyed == true)
            throw new ObjectDisposedException(nameof(Agent));

        // 步骤判定：当前步骤是 WaitInputStep 才唤醒（set TCS 转接），否则早退。
        if (FlowSystem?.CurrentStep is WaitInputStep waitStep)
            waitStep.TryAcceptRetry();
        else if (FlowSystem?.CurrentStep is null)
            _pendingStartupRetry = true; // 启动窗口暂存
        else
            _pendingRetry = true; // R18：忙碌态暂存，回 WaitInput 时消费（静默重试不丢）
    }

    /// <summary>启动窗口暂存输入（RunAsync 启动前到达，FlushPendingInputs 消费）。</summary>
    private string? _pendingStartupInput;

    /// <summary>启动窗口暂存重试（RunAsync 启动前到达）。</summary>
    private bool _pendingStartupRetry;

    /// <summary>系统注入暂存（QI21=a：grill 提问/审查请求/nag 在目标 agent 忙碌时暂存，回 WaitInputStep 时冲洗）。单槽（grill 严格串行，一次仅一个 pending）。</summary>
    private string? _pendingSystemInput;

    /// <summary>静默重试暂存（R18 阶段4补充：RequestRetry 忙碌时暂存，回 WaitInputStep 时消费）。单槽。</summary>
    private volatile bool _pendingRetry;

    /// <summary>消费静默重试暂存（WaitInputStep 进入时检查，true 则发起 BuildContext）。</summary>
    internal bool ConsumePendingRetry()
    {
        var r = _pendingRetry;
        _pendingRetry = false;
        return r;
    }

    /// <summary>
    /// 设置静默重试暂存标志（错误退避重试收编用）——置位后下一轮 WaitInputStep 进入时经 <see cref="ConsumePendingRetry"/> 消费。
    /// 用于 RunFlowSystem 错误重试路径：EnterIdle 后 WaitInputStep 尚未重新挂起，直接 RequestRetry（TryAcceptRetry）会命中
    /// 上一轮遗留的旧 _retryTcs 而被下一轮重建丢失，故改走缓冲标志。
    /// </summary>
    internal void SetPendingRetry() => _pendingRetry = true;

    /// <summary>
    /// 冲洗启动窗口暂存（RunFlowSystem.RunAsync 设初始步骤后调用）：
    /// 把 RunAsync 启动前到达的输入/重试注入初始 WaitInputStep（经其 pending 缓冲消费）。
    /// </summary>
    internal void FlushPendingInputs()
    {
        if (FlowSystem?.CurrentStep is not WaitInputStep waitStep) return;

        if (_pendingStartupInput is { } content)
        {
            _pendingStartupInput = null;
            waitStep.TryAcceptInput(content);
        }
        if (_pendingStartupRetry)
        {
            _pendingStartupRetry = false;
            waitStep.TryAcceptRetry();
        }
    }

    /// <summary>
    /// 冲洗系统注入暂存（RunFlowSystem 推进到 WaitInputStep 时调用）：
    /// 把忙碌期间暂存的 grill 提问/审查请求/nag 注入 WaitInputStep。
    /// </summary>
    internal void FlushPendingSystemInput()
    {
        if (_pendingSystemInput is not { } content) return;
        _pendingSystemInput = null;
        if (FlowSystem?.CurrentStep is WaitInputStep waitStep)
            waitStep.TryAcceptInput(content);
    }

    // ===== 强类型 System 属性 =====

    /// <summary>流程执行者（步骤机推进循环，同程序集内 DebugSystem 访问）。</summary>
    internal RunFlowSystem? FlowSystem { get; private set; }

    /// <summary>是否空闲（当前步骤为 null 或 WaitInputStep 挂起）。QI10c=a。</summary>
    internal bool IsFlowIdle => FlowSystem?.CurrentStep is null or WaitInputStep;

    /// <summary>是否等待句柄（当前步骤为 WaitHandlesStep）。QI10c=a。</summary>
    internal bool IsWaitingHandles => FlowSystem?.CurrentStep is WaitHandlesStep;

    /// <summary>验证用上帝机制（测试/program 直接访问）。</summary>
    public DebugSystem? DebugSystem { get; private set; }

    // ===== System 注册 =====

    /// <summary>创建附着的 System：RunFlowSystem（执行者）+ DebugSystem，并注册主干 5 步骤。</summary>
    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        var contract = Agent.RegistrationOrderContract;
        var contextBuild = owner.ContextManager!.BuildSystem
            ?? throw new InvalidOperationException($"ContextManagerModule.BuildSystem 未创建——AgentFlowModule 必须最后注册。{contract}");
        var selection = owner.AiService!.SelectionSystem
            ?? throw new InvalidOperationException($"AiServiceModule.SelectionSystem 未创建——AgentFlowModule 必须最后注册。{contract}");
        var request = owner.AiService!.RequestSystem
            ?? throw new InvalidOperationException($"AiServiceModule.RequestSystem 未创建——AgentFlowModule 必须最后注册。{contract}");
        var replyParse = owner.Conversation!.ParseSystem
            ?? throw new InvalidOperationException($"ConversationModule.ParseSystem 未创建——AgentFlowModule 必须最后注册。{contract}");
        var roleSwitch = owner.Role!.RoleSwitchSystem
            ?? throw new InvalidOperationException($"RoleModule.RoleSwitchSystem 未创建——AgentFlowModule 必须最后注册。{contract}");

        FlowSystem = new RunFlowSystem(this, owner, contextBuild, selection, request, replyParse, roleSwitch);

        // 注册主干 5 步骤（QI3a）
        var steps = new IStep[]
        {
            new WaitInputStep(owner),
            new BuildContextStep(owner),
            new RequestStep(owner),
            new ParseStep(owner),
            new WaitHandlesStep(owner),
        };
        var stepIds = new[]
        {
            StepIds.WaitInput, StepIds.BuildContext, StepIds.Request, StepIds.Parse, StepIds.WaitHandles,
        };
        for (var i = 0; i < steps.Length; i++)
        {
            steps[i].GlobalInitialize(); // R1/Q3a：agent 级一次性初始化
            steps[i].Validate();         // R1/Q3b：配置合法性检测（fail-fast）
            FlowSystem.RegisterStep(stepIds[i], steps[i]);
        }
        ParseStepInstance = (ParseStep)steps[3];

        DebugSystem = new DebugSystem(this, owner);

        yield return FlowSystem;
        yield return DebugSystem;
    }

    // ===== 流程控制门户（归档重构 I2-a/I5-a/I6-a/I11-a，2026-08-18）=====

    /// <summary>暂停待定标志（执行者 OCE 分支查此标志转 PausedStep）。</summary>
    private bool _pausePending;

    /// <summary>挂起区单槽：被暂停的原步骤 Id（PausedStep 快照 SuspendedStepId 来源）。</summary>
    private string? _suspendedStepId;

    /// <summary>是否暂停待定（RunFlowSystem OCE 分支查询）。</summary>
    internal bool PausePending => _pausePending;

    /// <summary>被暂停的原步骤 Id（PausedStep 快照用）。</summary>
    internal string? SuspendedStepId => _suspendedStepId;

    /// <summary>清暂停待定标志 + 挂起区（执行者转 PausedStep 后调用）。</summary>
    internal void ClearPausePending()
    {
        _pausePending = false;
        _suspendedStepId = null;
    }

    /// <summary>
    /// 流程归档入口（I2-a）——[CallerMemberName] 白名单校验调用方方法名 ∈
    /// {"Archive","TriggerGlobalArchive","TriggerSingleArchive","PersistSnapshot"}，非白名单抛 InvalidOperationException（防御性防误调用，非防恶意）。
    /// 校验通过写「当前步骤 Id」+ 调当前步骤 Archive(writer) 写片段。
    /// </summary>
    internal void ArchiveCurrentStep(ArchiveWriter writer, [CallerMemberName] string caller = "")
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (!s_archiveCallerWhitelist.Contains(caller))
            throw new InvalidOperationException(
                $"归档调用链校验失败：调用方方法名 '{caller}' 不在白名单内（Archive/TriggerGlobalArchive/TriggerSingleArchive/PersistSnapshot）");
        ArchiveCurrentStepCore(writer);
    }

    private static readonly HashSet<string> s_archiveCallerWhitelist = new(StringComparer.Ordinal)
    {
        "Archive", "TriggerGlobalArchive", "TriggerSingleArchive", "PersistSnapshot",
    };

    /// <summary>写「当前步骤 Id + 步骤片段」（无校验核心；WriteArchive 模块序列化路径直接调）。</summary>
    private void ArchiveCurrentStepCore(ArchiveWriter writer)
    {
        var step = FlowSystem?.CurrentStep;
        string? stepId;
        if (step is PausedStep paused)
        {
            // PausedStep：步骤位置标记为 paused，另写被暂停原步骤 Id（读档还原挂起区）
            stepId = StepIds.PausedStep;
            writer.Write("suspendedStepId", paused.OriginalStepId);
        }
        else
        {
            stepId = FlowSystem?.GetStepId(step);
        }
        if (stepId is not null)
        {
            writer.Write("stepId", stepId);
            UpdateStepIdInMetadata(stepId);
        }
        if (step is not null)
            step.Archive(writer);
    }

    /// <summary>把当前步骤 Id 写回该 agent 的归档元数据（BuildSnapshot 的 StepId 来源，I3）。</summary>
    private void UpdateStepIdInMetadata(string stepId)
    {
        var archiveManager = Owner?.AgentTask?.ArchiveManager;
        var mainHandle = Owner?.MainHandle;
        if (archiveManager is null || mainHandle is null)
            return;
        var existing = archiveManager.Find(mainHandle.HandleId);
        archiveManager.Register(new AgentArchiveMetadata
        {
            HandleId = mainHandle.HandleId,
            ParentHandleId = existing?.ParentHandleId,
            TargetAgentId = mainHandle.TargetAgentId,
            StepId = stepId,
            Intent = existing?.Intent ?? ArchiveIntent.StopTerminate,
            PendingUserInput = existing?.PendingUserInput,
            ConversationBoundary = existing?.ConversationBoundary ?? 0,
            Purpose = existing?.Purpose,
            DelegationTypeId = existing?.DelegationTypeId,
            ChildArchiveId = existing?.ChildArchiveId,
            Reports = existing?.Reports ?? new(),
        });
    }

    /// <summary>是否处于暂停态（当前步骤为 PausedStep）——UI 判定可操作窗口与暂停/恢复切换。</summary>
    internal bool IsPaused => FlowSystem?.CurrentStep is PausedStep;

    /// <summary>暂停门户（I5-a）——设 _pausePending + 记录挂起区原步骤 Id + 调当前步骤 Pause() + 触发步骤级 CTS 取消。</summary>
    internal void PauseCurrentStep()
    {
        var step = FlowSystem?.CurrentStep;
        if (step is null || step is PausedStep)
            return;
        _pausePending = true;
        _suspendedStepId = FlowSystem!.GetStepId(step);
        step.Pause();
        FlowSystem.CancelStep();
    }

    /// <summary>恢复门户（I5-a）——仅当前步骤为 PausedStep 时调 Resume()（执行者 Resolve 原步骤重新 RunAsync）。</summary>
    internal void ResumeCurrentStep()
    {
        if (FlowSystem?.CurrentStep is PausedStep paused)
            paused.Resume();
    }

    /// <summary>中止门户（I6-a）——调当前步骤 AbortAsync（含 PausedStep 切入）。</summary>
    internal async Task AbortCurrentStepAsync()
    {
        if (FlowSystem?.CurrentStep is { } step)
            await step.AbortAsync().ConfigureAwait(false);
    }

    /// <summary>停止待定标志（阶段 4 G2）——stop/prestop 门户设，执行者两处检查分支消费后清除。</summary>
    private volatile bool _stopPending;

    /// <summary>是否停止待定（RunFlowSystem 正常推进前/OCE 分支查询）。</summary>
    internal bool StopPending => _stopPending;

    /// <summary>清停止待定标志（执行者拦截停驻后调用）。</summary>
    internal void ClearStopPending() => _stopPending = false;

    /// <summary>
    /// 步骤 stop 门户（I11-a，阶段 4 G2）——设停止待定标志 + 调当前步骤 Stop()（立即中断在途活动，有损失）。
    /// </summary>
    internal void StopCurrentStep()
    {
        var step = FlowSystem?.CurrentStep;
        if (step is null)
            return;
        _stopPending = true;
        step.Stop();
    }

    /// <summary>
    /// 步骤 prestop 门户（I11-a，阶段 4 G2）——设停止待定标志 + await 步骤 PrestopAsync()。
    /// 裁定 1：PrestopAsync 先 await 本步骤流程自然完成（无损失），完成后执行者 StopPending 分支拦截停驻 WaitInput。
    /// </summary>
    internal async Task PrestopCurrentStepAsync()
    {
        var step = FlowSystem?.CurrentStep;
        if (step is null)
            return;
        _stopPending = true;
        await step.PrestopAsync().ConfigureAwait(false);
    }

    // ===== 主 agent 空闲自动归档（G3/R3，Q12-a，2026-08-18）=====

    private volatile bool _autoArchiveRunning;
    private readonly object _autoArchiveGate = new();

    /// <summary>
    /// 主 agent 空闲自动归档（内核触发，fire-and-forget）——RunFlowSystem 推进到 WaitInput 空闲时调用：
    /// 经 Owner 归档 System 调 Archive(AutoSave)，随后滚动清理（保留 3 版）。
    /// 防重入：上次归档未完成则跳过本次（漏几次无害）。AutoSave 语义 = 事后分析存档（不恢复不唤醒），
    /// 快照一致性要求低，可接受异步捕获的空闲附近状态（R19）。
    /// </summary>
    internal void TriggerAutoSaveArchive()
    {
        if (Owner?.IsMainAgent != true || Owner.IsDestroyed)
            return;

        lock (_autoArchiveGate)
        {
            if (_autoArchiveRunning)
                return;
            _autoArchiveRunning = true;
        }

        _ = Task.Run(() =>
        {
            try
            {
                var archiveSystem = Owner.Archive?.ArchiveSystem;
                if (archiveSystem is null)
                    return;
                archiveSystem.Archive(Owner, ArchiveReason.AutoSave);
                archiveSystem.TrimAutoVersionsForTree();
            }
            catch
            {
                // AutoSave 失败静默（事后分析存档，漏归档无害）
            }
            finally
            {
                lock (_autoArchiveGate)
                    _autoArchiveRunning = false;
            }
        });
    }

    // ===== 归档序列化 =====

    /// <summary>无参构造（反射创建空壳 + 外部直接构造）。</summary>
    public AgentFlowModule() { }

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        // 流程状态经「当前步骤 Id + 步骤片段」写出（归档调用链的流程分区入口归本模块）。
        // pendingSignals/blockingLayers 旧分区已随阶段 3 删除（被步骤片段结构性取代，Q13-a）。
        ArchiveCurrentStepCore(writer);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        // 读步骤片段：suspendedStepId（PausedStep 快照还原挂起区）+ pendingInput（WaitInput 快照回填）
        _suspendedStepId = reader.ReadNullableString("suspendedStepId");
        if (reader.ReadNullableString("pendingInput") is { } pendingInput)
            _pendingStartupInput = pendingInput;
    }

    /// <summary>销毁回调：Complete BroadcastBlock + 清理委托超时 Timer。</summary>
    protected internal override void OnDestroy()
    {
        _eventBlock.Complete();
        StopDelegationTimeoutTimer();
    }

    /// <summary>子句柄汇报到达标志（R14 阶段4补充）——忙碌态汇报续跑暂存。OnChildReport 置位，BuildContextStep 完成时清零。</summary>
    private volatile bool _childReportArrived;

    /// <summary>是否存在未消费的子句柄汇报（WaitInputStep 进入时检查）。</summary>
    internal bool ChildReportArrived => _childReportArrived;

    /// <summary>清零子句柄汇报标志（BuildContextStep 完成汇报注入后调用）。</summary>
    internal void ClearChildReportArrived() => _childReportArrived = false;

    /// <summary>
    /// 子句柄汇报到达（推模式，阶段 5）——句柄 SetReport 后经父句柄反查父 agent 显式调用本方法，
    /// 先置汇报到达标志（忙碌态续跑暂存，R14），再转接到当前步骤 OnChildReport（默认空实现；仅 WaitInputStep/WaitHandlesStep 重载）。
    /// 取代旧「WaitInputStep 拉模式 WhenAny 轮询活跃句柄 Completion」——汇报由推模式精确驱动唤醒。
    /// </summary>
    internal void OnChildReport()
    {
        _childReportArrived = true;
        // 子 agent 汇报 = 外部输入，重置空回复 nag 退避计数（Q5 裁定 b：用户消息/新委托/子 agent 汇报三类外部输入均重新激活 nag）
        ParseStepInstance?.ResetIdleNudge();
        LastInputWasUser = false;
        FlowSystem?.CurrentStep?.OnChildReport();
    }

    /// <summary>重置空回复 nag 退避计数（新委托到达时由 MainAgentDelegationService 调用，Q5 裁定 b——退避后重新激活 nag）。</summary>
    internal void ResetIdleNudge() => ParseStepInstance?.ResetIdleNudge();
}
