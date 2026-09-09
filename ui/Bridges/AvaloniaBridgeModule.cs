using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks.Dataflow;

using Orange.Ams;
using Orange.Ams.App;
using Orange.Ams.Bridges;
using Orange.Ams.Context;
using Orange.Ams.Editing;
using Orange.Ams.Handles;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;
using Orange.Ams.UI.Signals;
using Orange.Ams.UI.ViewModels;

namespace Orange.Ams.UI.Bridges;

/// <summary>
/// Avalonia 桥接模块--继承 BridgeModuleBase（内核抽象），承载 Avalonia UI 宿主的桥接身份。
/// 经 UiSignal 投递 ViewModel（ADR 0034，不使用 IOutputRenderer）。
/// 四公开 API override 保留 Playground 兼容；GUI 专属门户方法（Submit/Interrupt/SelectAgent/SelectChatItem）为非 abstract。
/// </summary>
public sealed class AvaloniaBridgeModule : BridgeModuleBase
{
    private AvaloniaBridgeSystem? _bridgeSystem;
    private FlowMonitorModule? _flowMonitor;
    private InterruptModule? _interruptModule;
    private CancellationTokenSource? _cts;
    private Task? _runFlowTask;
    private EditHandle? _currentHandle;

    /// <summary>存档互斥锁：防自动存档（FlowIdle 触发）与手动保存并发导致版本号竞态。</summary>
    private readonly object _archiveLock = new();

    /// <summary>FQ1：中断标记。主 agent 中断时设 true，HandleEventAsync 据此吞没软取消产生的 ErrorSignal。</summary>
    internal bool IsInterrupting;

    /// <summary>根句柄已全局归档标记（R8）——GlobalStop/GlobalPrestop 后置 true，FlowIdle 据此跳过主 agent 自动存档（防竞态）。</summary>
    internal bool IsRootArchived;

    public AvaloniaBridgeModule() { }

    /// <summary>VM 订阅入口--信号在 UI 线程触发（由 System.Emit 保证）。</summary>
    public event Action<UiSignal>? SignalEmitted;

    /// <summary>System 调用：在 UI 线程触发 SignalEmitted 事件。统一注入 AtId（= 本桥接的主 agent Id，S2 多 AT 分流依据）。</summary>
    internal void RaiseSignal(UiSignal signal)
        => SignalEmitted?.Invoke(signal with { AtId = Owner?.Id ?? Guid.Empty });

    /// <summary>门户方法调用：委托 System.Emit（经 CheckAccess 判断线程）。</summary>
    private void Emit(UiSignal signal) => _bridgeSystem?.Emit(signal);

    /// <summary>流程监视器模块（仅主 agent）。</summary>
    internal FlowMonitorModule? FlowMonitor => _flowMonitor;

    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        // 创建并注册 FlowMonitorModule（Q1 裁定：ModuleBase + 手动 CreateSystems）
        _flowMonitor = new FlowMonitorModule();
        _flowMonitor.Register(owner);
        foreach (var _ in _flowMonitor.CreateSystems(owner)) { } // 触发 System 创建
        _flowMonitor.Initialize();

        // S9：创建并注册 InterruptModule（请求级 CT 软取消，仅主 agent 注入）
        _interruptModule = new InterruptModule();
        _interruptModule.Register(owner);
        foreach (var _ in _interruptModule.CreateSystems(owner)) { }

        _bridgeSystem = new AvaloniaBridgeSystem(this, owner);
        _bridgeSystem.SetupLink(owner.AgentFlow!);
        yield return _bridgeSystem;
    }

    /// <summary>拉取完整状态树快照 + 转为 UI DTO（供桥接层发送 AgentTreeChangedSignal）。</summary>
    internal IReadOnlyList<AgentTreeNodeDto> BuildTreeDto()
    {
        if (_flowMonitor is null) return Array.Empty<AgentTreeNodeDto>();
        var snapshot = _flowMonitor.GetTreeSnapshot();
        return snapshot.Select(ConvertToDto).ToList();
    }

    /// <summary>获取指定 agent 的当前展示态（供 BuildActiveAgentInfo 用）。</summary>
    internal AgentNodeState GetDisplayState(Guid agentId)
    {
        // 从内核步骤机映射三态：WaitHandles → WaitingHandles（常亮），其他非空闲 → Active（呼吸），空闲 → Idle（熄灭）。
        var agent = AgentRegistry.Get(agentId);
        if (agent is null) return AgentNodeState.Idle;
        var flow = agent.AgentFlow;
        if (flow is null) return AgentNodeState.Idle;
        if (flow.IsWaitingHandles) return AgentNodeState.WaitingHandles;
        return flow.IsFlowIdle ? AgentNodeState.Idle : AgentNodeState.Active;
    }

    /// <summary>获取指定 agent 的当前 RoleId（反腐蚀层只读门户）。
    /// 供主 VM 检测 Role 切换（grill 对齐者 SwitchToImplementation）→ 触发对话/Inspector 刷新。</summary>
    public string? GetAgentRoleId(Guid agentId)
        => AgentRegistry.Get(agentId)?.Role?.RoleId;

    /// <summary>内部 MonitorNode -> AgentTreeNodeDto 转换器。</summary>
    private static AgentTreeNodeDto ConvertToDto(MonitorNode node)
    {
        var state = node.IsArchived
            ? AgentNodeState.Archived
            : node.IsWaitingHandles == true ? AgentNodeState.WaitingHandles
            : node.IsActive == true ? AgentNodeState.Active : AgentNodeState.Idle;

        ArchiveReasonKind? archiveReason = node.IsArchived
            ? (node.HasReport ? ArchiveReasonKind.ReportSubmitted : ArchiveReasonKind.RuntimeInterrupted)
            : null;

        var isTempAgent = !node.IsArchived && IsTempAgent(node.AgentId);

        return new AgentTreeNodeDto(
            node.DisplayName,
            node.AgentId,
            node.ArchiveId,
            node.IsArchived,
            node.HasReport,
            node.ReportTypeId,
            node.DelegationTypeId,
            node.Children.Select(ConvertToDto).ToList(),
            state,
            archiveReason,
            node.HasActiveInternalDelegation,
            isTempAgent,
            CanStop: !node.IsArchived && !isTempAgent && ComputeCanStop(node.AgentId),
            IsPaused: !node.IsArchived && IsAgentPausedCore(node.AgentId));
    }

    /// <summary>查询 agent 是否处于暂停态（暂停=编辑安全窗口）。供 DTO 树传导 + 级联恢复找暂停根 + VM 暂停/恢复切换判定。</summary>
    private static bool IsAgentPausedCore(Guid agentId)
    {
        var agent = AgentRegistry.Get(agentId);
        return agent is not null && agent.AgentFlow?.IsPaused == true;
    }

    /// <summary>是否为临时 agent（grill 解答者/验收者）——不允许直接中止（R3）。</summary>
    private static bool IsTempAgent(Guid agentId)
    {
        var agent = AgentRegistry.Get(agentId);
        return agent is not null
            && (agent.GetModule<GrillAnswererModule>() is not null
                || agent.GetModule<GrillReviewerModule>() is not null);
    }

    /// <summary>
    /// 可归档运行态判定（R8/IQ9b，S21 恢复 + 2026-08-16 修复）——仅此状态可单 agent Stop（agent 按钮，DTO CanStop 驱动）。
    /// 可归档运行态 = 经 AT 句柄树字典判定本 agent 主句柄下无活跃子 agent 句柄（未等待子 agent）
    /// + FlowState 非空闲（Running：LLM 请求中 / WaitingLayer：工具执行等待中）；其他状态不显示按钮。
    /// 与 AgentHandle.Archive 三分分流语义一致（FlowState == Idle 才是空闲，非 Idle 即"可归档运行态"）。
    /// </summary>
    private static bool ComputeCanStop(Guid agentId)
    {
        if (agentId == Guid.Empty) return false;
        var agent = AgentRegistry.Get(agentId);
        if (agent is null || agent.IsDestroyed) return false;

        // 可归档运行态判定（经 AT 句柄树字典判有无活跃子 agent 句柄）。
        // 仅"真正等待子 agent 完成"（TargetAgentId 非空的委托句柄）阻断按钮：内部委托句柄
        // （TargetAgentId==null）与临时 agent 句柄（TempAgentHandle）不阻断——与 ResolveStopTargetHandle 路由能力对齐。
        bool hasChildAgentHandle = agent.AgentTask is not null
            && agent.MainHandle is not null
            && agent.AgentTask.Handles.GetChildren<AgentHandle>(agent.MainHandle)
                .Any(h => h is not TempAgentHandle && h.TargetAgentId is not null);
        // 非空闲（Running / WaitingLayer）即运行中——子 agent 执行工具等待时是 WaitingLayer（ADR 0026），
        // 仅判 Running 会导致等待工具期间按钮不显示（中止按钮失效，2026-08-16 修复）。
        // 显式模式匹配避免 FlowState? 可空枚举的 null 语义陷阱（AgentFlow 为 null 时 false）。
        bool nonIdle = agent.AgentFlow?.IsFlowIdle == false;
        return !hasChildAgentHandle && nonIdle;
    }

    public override void Start(CancellationToken externalCt)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        _bridgeSystem!.ResetIdle();
        IsRootArchived = false;
        // I11：主 agent 运行经 AT 托管（AT 创建根句柄 + Initialize 链接宿主 ct + RunAsync），生成逻辑迁入 AT。
        _runFlowTask = Owner!.AgentTask!.RunAsync(_cts.Token);
        // R11/S19 + S21：读档触发经根句柄 Restore(true, rootMeta)（root-handle.json）——根句柄经归档管理器
        // 元数据递归读档子 agent（元数据已由 LoadMainAgent 恢复），续跑分流按 rootMeta 状态执行。
        var rootMeta = LoadRootHandleMetadata();
        if (rootMeta is not null)
            _ = RestoreFromRootMetaAsync(rootMeta);
    }

    /// <summary>
    /// R9 根句柄读档（S21 恢复）——宿主经根句柄触发读档。
    /// 根句柄 Restore(true, rootMeta)：子句柄经归档管理器元数据递归读档（R11 元数据已恢复）。
    /// </summary>
    private async Task RestoreFromRootMetaAsync(AgentArchiveMetadata rootMeta)
    {
        try
        {
            await Owner!.AgentTask!.RootHandle.Restore(true, rootMeta);
        }
        catch
        {
            // 读档恢复失败不阻塞 UI（与现有静默一致）
        }
    }

    /// <summary>Q11/S8：清理桥接资源--取消全局事件订阅 + Dispose 链接 + 清理 FlowMonitorModule。在 OrangeApp.Shutdown 中于 agent.Destroy 前调用。</summary>
    public override void Cleanup()
    {
        _bridgeSystem?.Cleanup();
        _flowMonitor?.MonitorSystem?.Cleanup();
    }

    // ═══════════════════════════════════════════════════════════
    //  GUI 门户方法（非 abstract，GUI 专属）
    // ═══════════════════════════════════════════════════════════

    /// <summary>提交用户输入（fire-and-forget，不等待流程完成）。IsBusy 由后续 FlowEvent 触发的树拉取驱动。</summary>
    public void Submit(string input)
    {
        if (Owner is null) return;
        Owner.AgentFlow!.SubmitUserInput(input);
        Emit(new UserInputSubmittedSignal(Owner.Id, input));
        // R1: 发送请求时立即刷新树（agent 置 Active），使中断在请求/流式期间可用
        Emit(new AgentTreeChangedSignal(BuildTreeDto()));
    }

    /// <summary>空输入续跑门户：静默重试（不写对话历史），驱动 agent 重新构建上下文并发起请求。</summary>
    public void RequestRetry()
    {
        if (Owner is null) return;
        Owner.AgentFlow!.RequestRetry();
        // 不 Emit UserInputSubmittedSignal（不写历史、不加 User 条目）；仅刷新树使 IsBusy 置 true
        Emit(new AgentTreeChangedSignal(BuildTreeDto()));
    }

    // ═══════════════════════════════════════════════════════════
    //  双中止门户（R8/Q10：顶部菜单全局归档 + agent 按钮单 agent Stop）
    // ═══════════════════════════════════════════════════════════

    /// <summary>
    /// 全局中止并归档（"立即退出"，R8）——主 agent 根句柄同步中止（Stop，立即归档整树）。
    /// 整树递归归档由句柄 Stop → Archive 挂起态递归完成（S4）；根句柄元数据写项目级目录（Q1/IQ7a）。
    /// </summary>
    public void GlobalStop()
    {
        if (Owner is null || Owner.IsDestroyed) return;
        // [归档重构·阶段 2] 全局停止经 AT 编排（StopAll：先子后父，逐 agent 步骤 stop 门户）；句柄 Stop 已 no-op 化（停止语义上移步骤）。
        // root-handle.json 旧元数据路径保留（LastArchiveMetadata 随句柄收窄不再填充，实际写入归 AT 快照后续接线）。
        try
        {
            Owner.AgentTask!.StopAll();
            IsRootArchived = true;
            if (Owner.AgentTask.RootHandle.LastArchiveMetadata is { } meta)
                SaveRootHandleMetadata(meta);
        }
        catch
        {
            // 中止失败不阻塞 UI
        }
        Emit(new FlowInterruptedSignal(Owner.Id));
        // 2026-08-16 修复：中止后立即刷新树，使 CanStop 按钮即时消失（否则残留到下一次 FlowEvent）
        Emit(new AgentTreeChangedSignal(BuildTreeDto()));
    }

    /// <summary>
    /// 全局异步中断并归档（"完成当前任务后退出"，R8）——主 agent 根句柄异步中断（Prestop，执行完下一次异步操作后中止）。
    /// 递归子句柄 Prestop → 运行到可归档状态 → 自动归档；根句柄元数据写项目级目录。
    /// </summary>
    public async Task GlobalPrestop()
    {
        if (Owner is null || Owner.IsDestroyed) return;
        // [归档重构·阶段 2] 全局 prestop 经 AT 编排（PrestopAll：先子后父，兄弟并发）；句柄 Prestop 已 no-op 化。
        try
        {
            await Owner.AgentTask!.PrestopAll();
            IsRootArchived = true;
            if (Owner.AgentTask.RootHandle.LastArchiveMetadata is { } meta)
                SaveRootHandleMetadata(meta);
        }
        catch
        {
            // 中止失败不阻塞 UI
        }
        Emit(new FlowInterruptedSignal(Owner.Id));
        // 2026-08-16 修复：中止后立即刷新树，使 CanStop 按钮即时消失
        Emit(new AgentTreeChangedSignal(BuildTreeDto()));
    }

    /// <summary>
    /// 暂停 agent 子树（级联自顶向下，2026-08-18 裁定）——暂停 target 及其全部活跃后代。
    /// 每个节点经 PauseCurrentStep 挂起（内核 PausedStep 编辑安全窗口）；步骤级 Pause() 幂等，暂停已暂停节点为 no-op。
    /// 各节点暂停会投递 FlowPausedEvent → 桥接 System → UI 树刷新（暂停态 ▶ 显示）。
    /// </summary>
    public void PauseAgent(Guid agentId)
    {
        if (_flowMonitor is null) return;
        var target = FindSnapshotNode(_flowMonitor.GetTreeSnapshot(), agentId);
        if (target is null) return;
        foreach (var node in CollectSubtreePostOrder(target))
            AgentRegistry.Get(node.AgentId)?.AgentFlow?.PauseCurrentStep();
    }

    /// <summary>
    /// 恢复 agent 子树（级联自底向上，2026-08-18 裁定）——恢复包含 agentId 的最大暂停子树。
    /// 沿父链找暂停根 R（最高处暂停的祖先，含 target 自身），后序恢复 R 子树（先子后父）。
    /// 因暂停是连带的（父暂停 → 后代必暂停），非暂停祖先之上不可能再有暂停节点，找到首个非暂停祖先即终止。
    /// </summary>
    public void ResumeAgent(Guid agentId)
    {
        if (_flowMonitor is null) return;
        var target = FindSnapshotNode(_flowMonitor.GetTreeSnapshot(), agentId);
        if (target is null) return;

        var root = target;
        for (var cur = target; cur is not null; cur = cur.Parent)
        {
            if (!cur.IsArchived && IsAgentPaused(cur.AgentId))
                root = cur;
            else
                break;
        }
        foreach (var node in CollectSubtreePostOrder(root))
            AgentRegistry.Get(node.AgentId)?.AgentFlow?.ResumeCurrentStep();
    }

    /// <summary>查询 agent 是否处于暂停态（公开门户，供 VM 暂停/恢复切换判定）。</summary>
    public bool IsAgentPaused(Guid agentId) => IsAgentPausedCore(agentId);

    /// <summary>从 MonitorNode 树中按 AgentId 定位节点。</summary>
    private static MonitorNode? FindSnapshotNode(IEnumerable<MonitorNode> nodes, Guid agentId)
    {
        foreach (var node in nodes)
        {
            if (node.AgentId == agentId) return node;
            var found = FindSnapshotNode(node.Children, agentId);
            if (found is not null) return found;
        }
        return null;
    }

    /// <summary>收集子树节点（后序：先子后父），用于级联暂停/恢复。</summary>
    private static IEnumerable<MonitorNode> CollectSubtreePostOrder(MonitorNode root)
    {
        foreach (var child in root.Children)
            foreach (var node in CollectSubtreePostOrder(child))
                yield return node;
        yield return root;
    }

    /// <summary>
    /// 单 agent Stop（R8，agent 按钮）——仅对可归档运行态（管理器无 agent 句柄 + Running）的 agent 调用。
    /// 定位宿主句柄 → 先 MarkUserCancelled 置标记 → 中止（G1-a 迁移：经流程门户 AbortCurrentStepAsync，六方法 abort，internal 内核门户）。
    /// 主 agent 走 GlobalStop（经 AT StopAll）。
    /// </summary>
    public void StopAgent(Guid agentId)
    {
        if (Owner is null || Owner.IsDestroyed) return;
        var agent = AgentRegistry.Get(agentId);
        if (agent is null || agent.IsDestroyed) return;

        // 临时 agent（grill 解答者/验收者）拒绝直接中止（R3；CanStop 恒 false，按钮不显示，此处防御）
        if (IsTempAgent(agentId))
            return;

        if (agentId == Owner.Id)
        {
            GlobalStop();
            return;
        }

        // 单 agent 中止（经 AT 句柄树字典定位宿主句柄 → 流程中止门户）
        var target = ResolveStopTargetHandle(agent);
        if (target is null)
            return;
        try
        {
            if (target.BackendSystem is IDelegationService svc)
            {
                // 服务类委托：置用户取消标记（DelegationService.MarkUserCancelled）→ AbortCurrentStepAsync（中止汇报 + 转 WaitInput）→ Abort（LinkedCts.Cancel 终止子 agent 流程）
                if (svc is DelegationService service)
                    service.MarkUserCancelled();
                _ = AbortAgentAsync(agent);
                svc.Abort();
            }
            else if (target.BackendSystem is IDelegationBackendSystem modSys
                && modSys is SystemBase sb && sb.Host is Orange.Ams.DelegationBackendModule backendModule)
            {
                // 模块类委托（InternalDelegation 等，保持原样）
                backendModule.MarkUserCancelled();
                _ = AbortAgentAsync(agent);
                backendModule.OnUserCancel();
            }
            else
            {
                _ = AbortAgentAsync(agent);
            }
        }
        catch
        {
            // 中止失败不阻塞 UI
        }
        Emit(new FlowInterruptedSignal(agentId));
        // 2026-08-16 修复：中止后立即刷新树，使 CanStop 按钮即时消失（否则残留到下一次 FlowEvent）
        Emit(new AgentTreeChangedSignal(BuildTreeDto()));
    }

    /// <summary>
    /// 单 agent 中止（G1-a，2026-08-18）——经流程中止门户 AbortCurrentStepAsync（六方法 abort，internal 内核门户）。
    /// fire-and-forget：UI 中止不阻塞；异常吞掉（中止失败不阻断 UI）。
    /// </summary>
    private static async Task AbortAgentAsync(Agent agent)
    {
        try
        {
            if (agent.AgentFlow is { } flow)
                await flow.AbortCurrentStepAsync().ConfigureAwait(false);
        }
        catch
        {
            // 中止失败不阻塞 UI
        }
    }

    /// <summary>
    /// 定位单 agent Stop 的宿主句柄（R8/IQ9c，S21 恢复，经 AT 句柄树字典定位）：
    /// - 子 agent（有 DelegationModule）：父 agent AT 句柄树找 TargetAgentId 匹配的句柄；
    /// - 内部委托/无委托：本 agent AT 句柄树（排除临时 agent 句柄）。
    /// </summary>
    private static AgentHandle? ResolveStopTargetHandle(Agent agent)
    {
        var delModule = agent.GetModule<DelegationModule>();
        if (delModule is not null && delModule.ParentAgentId != Guid.Empty)
        {
            var parent = AgentRegistry.Get(delModule.ParentAgentId);
            return parent?.AgentTask is not null && parent.MainHandle is not null
                ? parent.AgentTask.Handles.GetChildren<AgentHandle>(parent.MainHandle)
                    .FirstOrDefault(h => h is not TempAgentHandle && h.TargetAgentId == agent.Id)
                : null;
        }
        return agent.AgentTask is not null && agent.MainHandle is not null
            ? agent.AgentTask.Handles.GetChildren<AgentHandle>(agent.MainHandle)
                .FirstOrDefault(h => h is not TempAgentHandle
                    && (h.TargetAgentId is null || h.TargetAgentId == agent.Id))
            : null;
    }

    // ═══════════════════════════════════════════════════════════
    //  根句柄项目级归档目录（S21 恢复：root-handle.json 随归档断裂屏蔽已恢复）
    // ═══════════════════════════════════════════════════════════
    /// <summary>根句柄归档元数据文件路径（项目级 .ams/archives 目录下单 json 文件）。</summary>
    private string RootHandlePath =>
        Path.Combine(Owner!.Archive!.Store.BaseDirectory, "root-handle.json");

    /// <summary>
    /// 写根句柄元数据到项目级归档目录。内容含所属主 agent Id 校验（新建/切换主 agent 时忽略旧文件）。
    /// </summary>
    private void SaveRootHandleMetadata(AgentArchiveMetadata meta)
    {
        try
        {
            var dir = Path.GetDirectoryName(RootHandlePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var payload = new RootHandleArchive(Owner!.Id, meta);
            File.WriteAllText(RootHandlePath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 写入失败静默（不阻塞退出）
        }
    }

    /// <summary>读根句柄元数据（读档激活用）。文件不存在或所属主 agent 不匹配返回 null。</summary>
    private AgentArchiveMetadata? LoadRootHandleMetadata()
    {
        try
        {
            var path = RootHandlePath;
            if (!File.Exists(path))
                return null;
            var payload = JsonSerializer.Deserialize<RootHandleArchive>(File.ReadAllText(path));
            return payload is { } p && p.AgentId == Owner!.Id && p.Meta is { } m && m.HandleId == "root-agent"
                ? m
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>根句柄归档元数据文件负载（含主 agent Id 校验，防切换主 agent 误用）。</summary>
    private sealed record RootHandleArchive(Guid AgentId, AgentArchiveMetadata? Meta);

    /// <summary>
    /// S9+IQ3 修订（R8）：统一中断入口。按 agentId 路由：
    /// 1. 临时 agent（grill 解答者/验收者）：拒绝直接中止（只在其生成者子 agent 中止时自动销毁）
    /// 2. 反思 agent（ReflectSubjectModule 专属）：经 ReflectionRuntime.FinishRequested 完成回调由宿主直接销毁
    /// 3. 子 agent / 4. 主 agent：迁移到 <see cref="StopAgent"/>（句柄 Stop 路径，R8）
    /// </summary>
    public void Interrupt(Guid agentId)
    {
        var agent = AgentRegistry.Get(agentId);
        if (agent is null) return;

        // 分支 1：临时 agent（grill 解答者/验收者）不允许直接中止，只在其生成者（子 agent）中止时自动销毁
        if (agent.GetModule<GrillAnswererModule>() is not null
            || agent.GetModule<GrillReviewerModule>() is not null)
            return;

        // 分支 2：反思 agent 中断——ReflectSubjectModule 是反思 agent 专属模块——经 ReflectionRuntime 完成回调由宿主
        // 直接销毁（反思 agent 无父、不归档，宿主管理其生命周期）
        if (agent.GetModule<ReflectSubjectModule>() is not null)
        {
            Orange.Ams.ReflectionRuntime.FinishRequested?.Invoke(agentId);
            Emit(new FlowInterruptedSignal(agentId));
            return;
        }

        // 分支 3/4：子 agent / 主 agent 改走句柄 Stop 路径（R8）
        StopAgent(agentId);
    }

    /// <summary>
    /// 保存主 agent 树（归档）。调 ArchiveSystem.Archive 递归归档整个 agent 树，不销毁。
    /// 返回存档 ID，失败返回 null。VM 已通过 CanSaveAgent 守门（仅主 agent + 空闲态）。
    /// </summary>
    public string? SaveMainAgent()
    {
        if (Owner is null || Owner.IsDestroyed) return null;
        lock (_archiveLock)
        {
            try
            {
                return Owner.Archive!.ArchiveSystem!.Archive(Owner, ArchiveReason.ExternalRequest);
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// 主 agent 空闲自动存档（FlowIdleEvent 触发，静默执行）。用 AutoSave 原因归档整树
    /// （子 agent 经 ArchiveReasonOverride 同样标记 AutoSave），随后滚动清理每树 auto 版本保留最新 3 个。
    /// 失败静默忽略；与 SaveMainAgent 共用互斥锁防版本号竞态。
    /// </summary>
    public void AutoSaveMainAgent()
    {
        if (Owner is null || Owner.IsDestroyed) return;
        lock (_archiveLock)
        {
            try
            {
                var archiveSystem = Owner.Archive!.ArchiveSystem;
                if (archiveSystem is null) return;
                archiveSystem.Archive(Owner, ArchiveReason.AutoSave);
                archiveSystem.TrimAutoVersionsForTree();
            }
            catch
            {
                // 自动存档失败静默忽略
            }
        }
    }

    /// <summary>
    /// 刷新当前 agent 对话历史（不触发 AgentSelectedSignal/AgentInfoSignal，仅 Emit HistoryLoadedSignal）。
    /// 用于 FlowIdleSignal 后刷新 BuildId 使实时消息可编辑，以及中断撤回后刷新列表。
    /// </summary>
    public void RefreshCurrentHistory(Guid agentId)
    {
        var agent = AgentRegistry.Get(agentId);
        if (agent is null) return;
        var entries = BuildHistoryEntries(agent);
        Emit(new HistoryLoadedSignal(agentId, entries));
    }

    /// <summary>选中 agent 节点（纯视图状态型门户）。连续 Emit 同步顺序执行（门户在 UI 线程）。</summary>
    public void SelectAgent(Guid? agentId, bool isArchived, string? archiveId)
    {
        var actualAgentId = agentId ?? Guid.Empty;
        Emit(new AgentSelectedSignal(actualAgentId, isArchived, archiveId));

        if (agentId is null)
            return; // 空选：不发 HistoryLoadedSignal 和 AgentInfoSignal

        if (!isArchived)
        {
            // 活跃节点：加载历史 + agent 信息
            var agent = AgentRegistry.Get(agentId.Value);
            if (agent is null) return;

            var entries = BuildHistoryEntries(agent);
            Emit(new HistoryLoadedSignal(agentId.Value, entries));

            var info = BuildActiveAgentInfo(agent);
            Emit(new AgentInfoSignal(info));
        }
        else
        {
            // 归档节点：仅发 agent 信息（不发历史）
            var info = BuildArchivedAgentInfo(agentId.Value, archiveId);
            Emit(new AgentInfoSignal(info));
        }
    }

    /// <summary>选中对话条目（纯视图状态型门户）。</summary>
    public void SelectChatItem(ChatItemViewModel item)
    {
        Emit(new ChatItemSelectedSignal(item));
    }

    // ═══════════════════════════════════════════════════════════
    //  编辑门户方法（ADR 0033）
    // ═══════════════════════════════════════════════════════════

    /// <summary>
    /// 开始模块编辑。匹配 moduleTypeId 的可编辑模块，构建 EditHandle。
    /// 切换编辑目标时自动 Invalidate 旧句柄（IQ2）。
    /// </summary>
    public EditHandle? BeginModuleEdit(Guid agentId, string moduleTypeId)
    {
        var agent = AgentRegistry.Get(agentId);
        if (agent is null) return null;

        foreach (var module in agent.GetEditableModules())
        {
            if (module is ModuleBase mb && mb.ModuleTypeId == moduleTypeId)
            {
                _currentHandle?.Invalidate();
                _currentHandle = new EditHandle(module, agentId);
                return _currentHandle;
            }
        }
        return null;
    }

    /// <summary>
    /// 按 BuildId 删除指定 agent 对话历史中的一条消息条目（供 UI 删除条目用）。
    /// 返回 true 表示找到并删除成功，false 表示未找到或 agent 不存在。
    /// </summary>
    public bool DeleteEntry(Guid agentId, string buildId)
    {
        var agent = AgentRegistry.Get(agentId);
        if (agent is null) return false;
        return agent.Conversation?.RemoveEntry(buildId) ?? false;
    }

    /// <summary>
    /// 开始条目编辑。匹配 buildId 的条目 record（UserRecord/AssistantRecord），构建 EditHandle。
    /// ToolCall 条目无 BuildId 不进入（IQ6）。ParseResultEntry 无 AssistantRecord 返回 null。
    /// </summary>
    public EditHandle? BeginEntryEdit(Guid agentId, string buildId)
    {
        var agent = AgentRegistry.Get(agentId);
        if (agent is null) return null;
        if (agent.Conversation is null) return null;

        IExternallyEditable? target = null;
        foreach (var entry in agent.Conversation.Entries)
        {
            if (entry.BuildId != buildId) continue;

            if (entry is UserInputEntry userInput)
            {
                target = userInput.Record;
                break;
            }
            if (entry is ParseResultEntry parseResult)
            {
                // IQ6：无 AssistantRecord 返回 null
                target = parseResult.AssistantRecord;
                break;
            }
        }

        if (target is null) return null;

        _currentHandle?.Invalidate();
        _currentHandle = new EditHandle(target, agentId);
        return _currentHandle;
    }

    /// <summary>获取编辑句柄的原快照（缓存，供策略生成编辑面板）。</summary>
    public JsonObject? GetSnapshot(EditHandle handle)
    {
        if (!handle.IsValid) return null;
        return handle.OriginalSnapshot;
    }

    /// <summary>应用编辑（委托给 handle.Apply）。门户方法仅转发。</summary>
    public EditResult ApplyEdit(EditHandle handle, JsonObject modifiedJson)
    {
        return handle.Apply(modifiedJson);
    }

    /// <summary>
    /// 删除可删除模块（外部删除接口）。匹配 moduleTypeId 的可删除模块并调其 DeleteSelf。
    /// 守卫：agent 销毁 / agent 运行中（不可删）/ 未命中。
    /// </summary>
    public DeleteResult DeleteModule(Guid agentId, string moduleTypeId)
    {
        var agent = AgentRegistry.Get(agentId);
        if (agent is null || agent.IsDestroyed)
            return DeleteResult.Fail("Agent 已销毁");

        if (agent.AgentFlow is { } af && !af.IsFlowIdle && !af.IsWaitingHandles && !af.IsPaused)
            return DeleteResult.Fail("Agent 运行中，不可删除模块");

        foreach (var module in agent.GetDeletableModules())
        {
            if (module is not ModuleBase mb || mb.ModuleTypeId != moduleTypeId)
                continue;

            try
            {
                module.DeleteSelf();
                return DeleteResult.Ok();
            }
            catch (Exception ex)
            {
                return DeleteResult.Fail(ex.Message);
            }
        }

        return DeleteResult.Fail("模块不存在或不可删除");
    }

    /// <summary>编辑保存成功后刷新 UI（IQ7）：重新拉取历史 + agent 信息并 Emit。</summary>
    public void RefreshAfterEdit(Guid agentId)
    {
        RefreshCurrentAgent(agentId);
    }

    /// <summary>请求刷新 agent 树快照（初始构建/手动刷新）。GUI 专属。</summary>
    internal void RefreshTree() => _bridgeSystem?.RefreshTree();

    /// <summary>
    /// 刷新当前 agent 的全部 UI 投影：对话历史 + Agent 信息（委托预览、子委托列表、可编辑模块等）。
    /// 用于 FlowIdleSignal 后和编辑保存后刷新 UI，使实时状态可展示。
    /// </summary>
    public void RefreshCurrentAgent(Guid agentId)
    {
        var agent = AgentRegistry.Get(agentId);
        if (agent is null) return;

        var entries = BuildHistoryEntries(agent);
        Emit(new HistoryLoadedSignal(agentId, entries));

        var info = BuildActiveAgentInfo(agent);
        Emit(new AgentInfoSignal(info));
    }

    // ═══════════════════════════════════════════════════════════
    //  四公开 API override（Playground 兼容，GUI 不调 SubmitAndWaitAsync）
    // ═══════════════════════════════════════════════════════════

    public override async Task SubmitAndWaitAsync(string input, CancellationToken ct)
    {
        _bridgeSystem!.ResetIdle();
        Owner!.AgentFlow!.SubmitUserInput(input);
        await _bridgeSystem.WaitForIdleAsync(ct).ConfigureAwait(false);
    }

    public override async Task WaitForCompletionAsync(CancellationToken ct)
    {
        if (_runFlowTask != null)
            await _runFlowTask.ConfigureAwait(false);
        _bridgeSystem!.Complete();
        await _bridgeSystem.Completion.ConfigureAwait(false);
    }

    public override async Task RunAsync(CancellationToken ct)
    {
        Start(ct);
        await WaitForCompletionAsync(ct).ConfigureAwait(false);
    }

    // ═══════════════════════════════════════════════════════════
    //  DTO 构建（内核类型 -> UI DTO，反腐蚀层）
    // ═══════════════════════════════════════════════════════════

    private static List<HistoryEntryDto> BuildHistoryEntries(Agent agent)
    {
        var entries = new List<HistoryEntryDto>();
        if (agent.Conversation is null) return entries;

        foreach (var entry in agent.Conversation.Entries)
        {
            switch (entry)
            {
                case UserInputEntry userInput:
                    entries.Add(new UserInputEntryDto(
                        userInput.Record.Content,
                        userInput.Record.CreatedAt.ToLocalTime(),
                        entry.BuildId));
                    break;

                case ParseResultEntry parseResult:
                    entries.Add(new ReplyEntryDto(
                        BuildReplyContent(parseResult),
                        parseResult.AssistantRecord?.CreatedAt.ToLocalTime() ?? DateTime.MinValue,
                        entry.BuildId));
                    break;
            }
        }
        return entries;
    }

    private static ReplyContentDto BuildReplyContent(ParseResultEntry parseResult)
    {
        var assistant = parseResult.AssistantRecord;
        var content = assistant?.Content;
        var toolCalls = new List<ToolCallDto>();
        foreach (var (call, result) in parseResult.GetToolRecords())
        {
            toolCalls.Add(new ToolCallDto(
                call.FunctionName,
                UnicodeDecoder.Decode(call.ArgumentsJson),
                result is not null ? UnicodeDecoder.Decode(result.ResultJson) : null,
                call.CreatedAt.ToLocalTime()));
        }
        return new ReplyContentDto(content, assistant?.ThinkingContent, toolCalls);
    }

    private AgentInfoDto BuildActiveAgentInfo(Agent agent)
    {
        var role = agent.Role?.RoleId ?? "(无)";
        var moduleCount = agent.AllModules.Count;

        DelegationInfoDto? delegation = null;
        var delModule = agent.GetModule<DelegationModule>();
        if (delModule is not null)
        {
            var formatted = delModule.FormattedDelegation;
            var preview = formatted.Length > 200 ? formatted[..200] + "..." : formatted;
            delegation = new DelegationInfoDto(
                delModule.ParentAgentId.ToString("N")[..8],
                delModule.DelegationTypeId,
                preview);
        }

        var subDelegations = new List<SubDelegationInfoDto>();
        if (agent.DelegationHandler is { } handler)
        {
            var archiveManager = agent.AgentTask?.ArchiveManager;
            // 服务类委托（活跃委托句柄）经门户实时投影
            foreach (var h in handler.GetActiveDelegationHandles())
            {
                var meta = archiveManager?.Find(h.HandleId);
                var childDelegation = h.TargetAgent?.GetModule<DelegationModule>();
                subDelegations.Add(new SubDelegationInfoDto(
                    h.DelegationId[..Math.Min(8, h.DelegationId.Length)],
                    meta?.DelegationTypeId ?? childDelegation?.DelegationTypeId ?? "",
                    h.TargetAgentId is { } childId ? childId.ToString("N")[..8] : "(未创建)",
                    childDelegation?.HasReport ?? false,
                    childDelegation?.ReportTypeId,
                    meta?.ChildArchiveId));
            }
            // 模块类委托（InternalDelegation/Grill）经门户 GetBackends
            foreach (var backend in handler.GetBackends())
            {
                subDelegations.Add(new SubDelegationInfoDto(
                    backend.DelegationId[..Math.Min(8, backend.DelegationId.Length)],
                    backend.DelegationTypeId,
                    backend.ResolveChildAgentId() == Guid.Empty ? "(未创建)" : backend.ResolveChildAgentId().ToString("N")[..8],
                    backend.HasReport,
                    backend.ReportTypeId,
                    backend.ChildArchiveId));
            }
        }

        // 可操作窗口 = 非运行 或 暂停（暂停=编辑安全窗口，2026-08-18 裁定）：暂停态不视为运行中。
        // 可编辑/可删除模块共用同口径：agent 未处于可操作窗口时按钮置灰且不响应交互（R4）。
        var isRunning = agent.AgentFlow is { } af2 && !af2.IsFlowIdle && !af2.IsWaitingHandles && !af2.IsPaused;

        // 可编辑模块列表（ADR 0033 IQ3 方案 a）
        var editableModules = new List<EditableModuleDto>();
        foreach (var m in agent.GetEditableModules())
        {
            if (m is not ModuleBase mb) continue;
            var snapshot = m.WriteSnapshot().ToJsonObject();
            var typeName = snapshot.TryGetPropertyValue("__type", out var tn) ? tn?.GetValue<string>() : null;
            editableModules.Add(new EditableModuleDto(
                mb.ModuleTypeId,
                GetModuleDisplayName(mb.ModuleTypeId),
                typeName ?? mb.ModuleTypeId,
                CanEdit: !isRunning));
        }

        // 可删除模块列表（外部删除接口；运行中的 agent 子树不可删——CanDelete 置灰）
        var deletableModules = new List<DeletableModuleDto>();
        foreach (var m in agent.GetDeletableModules())
        {
            if (m is not ModuleBase mb) continue;
            deletableModules.Add(new DeletableModuleDto(
                mb.ModuleTypeId,
                GetModuleDisplayName(mb.ModuleTypeId),
                CanDelete: !isRunning));
        }

        return new AgentInfoDto(
            agent.Id.ToString(),
            role,
            moduleCount,
            delegation,
            subDelegations,
            IsArchived: false,
            ArchiveId: null,
            HasReport: false,
            ReportTypeId: null,
            DelegationTypeId: delModule?.DelegationTypeId,
            EditableModules: editableModules,
            DeletableModules: deletableModules,
            State: GetDisplayState(agent.Id));
    }

    /// <summary>模块类型名 -> 友好显示名映射。</summary>
    private static string GetModuleDisplayName(string moduleTypeId) => moduleTypeId switch
    {
        "RoleModule" => "角色模块",
        "InstructionModule" => "指令模块",
        "KBConnectorModule" => "KB 连接器",
        "MemoryModule" => "记忆模块",
        "SkillModule" => "Skill 模块",
        "DelegationBackendModule" => "委托后端",
        "SubAgentBackendModule" => "子 Agent 委托后端",
        "GrillBackendModule" => "Grill 委托后端",
        "InternalDelegationBackendModule" => "内部委托后端",
        "PhasedPlanningBackendModule" => "分阶段计划委托后端",
        _ => moduleTypeId,
    };

    private static AgentInfoDto BuildArchivedAgentInfo(Guid agentId, string? archiveId)
    {
        // 归档节点信息：从归档管理器句柄元数据 + 子 agent 存档读取（服务类委托后端已不注册为模块）
        string role = "(归档)";
        string delegationTypeId = "";
        bool hasReport = false;
        string? reportTypeId = null;

        // 1. 从归档管理器句柄元数据查找归档信息（ChildArchiveId 匹配）
        foreach (var a in AgentRegistry.GetAll())
        {
            var archiveManager = a.AgentTask?.ArchiveManager;
            if (archiveManager is null)
                continue;
            var meta = archiveManager.AllMetadata()
                .FirstOrDefault(m => m.ChildArchiveId == archiveId && m.TargetAgentId == agentId);
            if (meta is not null)
            {
                delegationTypeId = meta.DelegationTypeId ?? "";
                break;
            }
        }

        // 2. 从子 agent 存档读角色与汇报状态（DelegationModule hasReport/reportTypeId + RoleModule roleId）
        var store = AgentRegistry.GetAll()
            .FirstOrDefault(x => x.AgentTask is not null && x.Archive is not null)?.Archive?.Store;
        if (store is not null && archiveId is not null)
        {
            var data = store.Load(archiveId);
            if (data?["modules"] is JsonArray modulesArr)
            {
                foreach (var item in modulesArr)
                {
                    if (item is not JsonObject moduleObj)
                        continue;
                    var typeName = moduleObj["typeName"]?.GetValue<string>();
                    var moduleData = moduleObj["data"] as JsonObject;
                    if (moduleData is null)
                        continue;
                    if (typeName == "DelegationModule")
                    {
                        hasReport = moduleData["hasReport"]?.GetValue<bool>() ?? false;
                        reportTypeId = moduleData["reportTypeId"]?.GetValue<string>();
                    }
                    else if (typeName == "RoleModule")
                    {
                        role = moduleData["roleId"]?.GetValue<string>() ?? "(归档)";
                    }
                }
            }
        }

        return new AgentInfoDto(
            agentId.ToString(),
            role,
            ModuleCount: 0,
            Delegation: null,
            SubDelegations: Array.Empty<SubDelegationInfoDto>(),
            IsArchived: true,
            ArchiveId: archiveId,
            HasReport: hasReport,
            ReportTypeId: reportTypeId,
            DelegationTypeId: delegationTypeId,
            EditableModules: Array.Empty<EditableModuleDto>(),
            DeletableModules: Array.Empty<DeletableModuleDto>(),
            State: AgentNodeState.Archived);
    }
}
