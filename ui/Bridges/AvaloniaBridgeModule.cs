using System.Text.Json.Nodes;
using System.Threading.Tasks.Dataflow;

using Orange.Ams;
using Orange.Ams.App;
using Orange.Ams.Bridges;
using Orange.Ams.Context;
using Orange.Ams.Editing;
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

    public AvaloniaBridgeModule() { }

    /// <summary>VM 订阅入口--信号在 UI 线程触发（由 System.Emit 保证）。</summary>
    public event Action<UiSignal>? SignalEmitted;

    /// <summary>System 调用：在 UI 线程触发 SignalEmitted 事件。</summary>
    internal void RaiseSignal(UiSignal signal) => SignalEmitted?.Invoke(signal);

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
        // 从 FlowMonitorFrame 拉取 FlowState + 转换为 AgentNodeState
        var agent = AgentRegistry.Get(agentId);
        if (agent is null) return AgentNodeState.Idle;
        var flowState = agent.AgentFlow?.FlowState ?? FlowState.Idle;
        return flowState switch
        {
            FlowState.Running => AgentNodeState.Active,
            FlowState.WaitingLayer => AgentNodeState.Active,
            FlowState.Idle => AgentNodeState.Idle,
            _ => AgentNodeState.Idle,
        };
    }

    /// <summary>内部 MonitorNode -> AgentTreeNodeDto 转换器。</summary>
    private static AgentTreeNodeDto ConvertToDto(MonitorNode node)
    {
        var state = node.IsArchived
            ? AgentNodeState.Archived
            : node.FlowState switch
            {
                FlowState.Running => AgentNodeState.Active,
                FlowState.WaitingLayer => AgentNodeState.Active,
                _ => AgentNodeState.Idle,
            };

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
            isTempAgent);
    }

    /// <summary>是否为临时 agent（grill 解答者/验收者）——不允许直接中止（R3）。</summary>
    private static bool IsTempAgent(Guid agentId)
    {
        var agent = AgentRegistry.Get(agentId);
        return agent is not null
            && (agent.GetModule<GrillAnswererModule>() is not null
                || agent.GetModule<GrillReviewerModule>() is not null);
    }

    public override void Start(CancellationToken externalCt)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        _bridgeSystem!.ResetIdle();
        _runFlowTask = Task.Run(() => Owner!.AgentFlow!.FlowSystem!.RunAsync(_cts.Token));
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

    /// <summary>
    /// S9+IQ3：统一中断入口。按 agentId 路由：
    /// - 主 agent（无 DelegationModule）：InterruptModule.Cancel() 软取消 + 设 IsInterrupting 标记 + Emit FlowInterruptedSignal
    /// - 子 agent（有 DelegationModule）：经父 agent 的 SubAgentBackendModule 调 OnUserCancel() + Emit FlowInterruptedSignal
    /// </summary>
    public void Interrupt(Guid agentId)
    {
        var agent = AgentRegistry.Get(agentId);
        if (agent is null) return;

        // R3: 临时 agent（grill 解答者/验收者）不允许直接中止，只在其生成者（子 agent）中止时自动销毁
        if (agent.GetModule<GrillAnswererModule>() is not null
            || agent.GetModule<GrillReviewerModule>() is not null)
            return;

        // 反思 agent 中断：ReflectSubjectModule 是反思 agent 专属模块——经 ReflectionRuntime 完成回调由宿主
        // 直接销毁（反思 agent 无父、不归档，宿主管理其生命周期）
        if (agent.GetModule<ReflectSubjectModule>() is not null)
        {
            Orange.Ams.ReflectionRuntime.FinishRequested?.Invoke(agentId);
            Emit(new FlowInterruptedSignal(agentId));
            return;
        }

        if (agent.GetModule<DelegationModule>() is not null)
        {
            // 子 agent 中断路径（S10）：查父 agent -> 遍历 SubAgentBackendModule 找匹配 ChildAgentId -> OnUserCancel()
            var parentAgentId = agent.GetModule<DelegationModule>()!.ParentAgentId;
            var parentAgent = AgentRegistry.Get(parentAgentId);
            if (parentAgent is not null)
            {
                foreach (var backend in parentAgent.GetModules<SubAgentBackendModule>())
                {
                    if (backend.ChildAgentId == agentId)
                    {
                        backend.OnUserCancel();
                        break;
                    }
                }
            }
            Emit(new FlowInterruptedSignal(agentId));
        }
        else
        {
            // 主 agent 中断路径（S9）：软取消 + 设标记（FQ1：吞没软取消产生的 ErrorSignal）
            IsInterrupting = true;
            _interruptModule?.Cancel();
            Emit(new FlowInterruptedSignal(agentId));
        }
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
        foreach (var backend in agent.GetModules<SubAgentBackendModule>())
        {
            subDelegations.Add(new SubDelegationInfoDto(
                backend.DelegationId[..Math.Min(8, backend.DelegationId.Length)],
                backend.DelegationTypeId,
                backend.ChildAgentId == Guid.Empty ? "(未创建)" : backend.ChildAgentId.ToString("N")[..8],
                backend.HasReport,
                backend.ReportTypeId,
                backend.ChildArchiveId));
        }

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
                typeName ?? mb.ModuleTypeId));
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
            State: GetDisplayState(agent.Id));
    }

    /// <summary>模块类型名 -> 友好显示名映射。</summary>
    private static string GetModuleDisplayName(string moduleTypeId) => moduleTypeId switch
    {
        "RoleModule" => "角色模块",
        "InstructionModule" => "指令模块",
        "KBConnectorModule" => "KB 连接器",
        _ => moduleTypeId,
    };

    private static AgentInfoDto BuildArchivedAgentInfo(Guid agentId, string? archiveId)
    {
        // 从父 agent 的 SubAgentBackendModule 查找归档信息
        string role = "(归档)";
        string delegationTypeId = "";
        bool hasReport = false;
        string? reportTypeId = null;

        foreach (var a in AgentRegistry.GetAll())
        {
            foreach (var backend in a.GetModules<SubAgentBackendModule>())
            {
                if (backend.ChildArchiveId == archiveId && backend.ChildAgentId == agentId)
                {
                    role = backend.BoundRoleId;
                    delegationTypeId = backend.DelegationTypeId;
                    hasReport = backend.HasReport;
                    reportTypeId = backend.ReportTypeId;
                    break;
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
            State: AgentNodeState.Archived);
    }
}
