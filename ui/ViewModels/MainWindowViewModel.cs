using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

using Orange.Ams;
using Orange.Ams.App;
using Orange.Ams.Assets;
using Orange.Ams.UI.Bridges;
using Orange.Ams.UI.Editing;
using Orange.Ams.UI.Rendering;
using Orange.Ams.UI.Signals;
using Orange.Ams.UI.Views;

namespace Orange.Ams.UI.ViewModels;

// ═══════════════════════════════════════════════════════════════════════════════
//  ViewModelBase
// ═══════════════════════════════════════════════════════════════════════════════

/// <summary>ViewModel 基类，提供 INotifyPropertyChanged + SetProperty。</summary>
public abstract class ViewModelBase : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    protected bool SetProperty<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
        return true;
    }
    protected void RaisePropertyChanged(string name)
        => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
}

// ═══════════════════════════════════════════════════════════════════════════════
//  MainWindowViewModel（主 VM--聚合三栏 + 输入命令 + 信号分发）
// ═══════════════════════════════════════════════════════════════════════════════

/// <summary>主窗口 ViewModel，聚合三栏子 VM + 输入命令。
/// 信号驱动：IsBusy 由 FlowIdleSignal/FlowInterruptedSignal 驱动清除；Submit 为 fire-and-forget。
/// 主 VM 不含选中节点/条目编排逻辑，仅转发输入到桥接门户。
/// 启动时先显示菜单视图（IsMenuVisible=true），用户选择 agent 类型后创建主 Agent 并切换到对话视图。</summary>
public sealed class MainWindowViewModel : ViewModelBase
{
    private OrangeApp? _app;
    private AvaloniaBridgeModule? _bridge;
    private readonly CancellationTokenSource _cts = new();
    private string _inputText = string.Empty;
    private bool _isBusy;
    private Guid _selectedAtId; // 当前选中 AT 的主 agent Id；Guid.Empty = 未选（中右合并面板）
    private bool _isEntryRoleList; // 新建任务面板内部子态：false=按钮态，true=入口 Role 列表态
    private Guid _currentAgentId;
    private string? _currentArchiveId; // S6：当前选中归档节点的 archiveId（激活用）
    private bool _currentIsArchived; // S6：当前选中是否为归档节点
    private bool _currentIsSubAgent; // grill/归档子agent激活：当前选中归档节点是否为子 agent（DelegationTypeId 非空）
    private string? _lastSelectedRoleId; // Role 切换检测：当前选中 agent 的 RoleId 基线（AgentSelectedSignal 重置，AgentTreeChangedSignal 对比）
    private ArchiveViewerViewModel? _archiveViewer; // S7：当前归档查看器 VM（单开模式）
    private Window? _archiveViewerWindow; // 归档查看器窗口引用（激活时需关闭）
    private FollowModeController? _followMode; // 跟随模式控制器（对话视图生命周期）
    private bool _isFollowModeEnabled; // 跟随模式开关（内存态，初始来自配置）
    private readonly Dictionary<Guid, AtConversationContext> _atContexts = new(); // per-AT 上下文（全部驻留）
    private AtConversationContext? _currentContext; // 当前选中 AT 的上下文
    private string _contextStatsText = "上下文 ≈ — tokens（估算）"; // 上下文窗口占用量统计条文本
    private ConversationListViewModel? _canSubmitSource; // 当前订阅 Items 变化的对话 VM（供 CanSubmit 重算）

    /// <summary>是否已选中 AT（左栏显示 agent 树 + 中右显示对话 + Inspector）。</summary>
    public bool IsConversationView => _selectedAtId != Guid.Empty;

    /// <summary>是否未选 AT（左栏显示 AT 栏 + 中右显示合并新建任务面板）。</summary>
    public bool IsNewTaskPanelView => _selectedAtId == Guid.Empty;

    /// <summary>新建任务面板是否处于入口 Role 列表态（false = 按钮态）。</summary>
    public bool IsEntryRoleListView => IsNewTaskPanelView && _isEntryRoleList;

    /// <summary>新建任务面板是否处于按钮态（false = 入口 Role 列表态）。</summary>
    public bool IsNewTaskButtonView => IsNewTaskPanelView && !_isEntryRoleList;

    /// <summary>左栏 AT 栏透明度（未选 AT=1，选中=0；配合 Transitions 平滑切换，B4）。</summary>
    public double AtPanelOpacity => IsNewTaskPanelView ? 1 : 0;

    /// <summary>左栏 agent 树透明度（选中 AT=1，未选=0）。</summary>
    public double AgentTreeOpacity => IsConversationView ? 1 : 0;

    /// <summary>中右合并面板透明度（未选 AT=1，选中=0）。</summary>
    public double NewTaskPanelOpacity => IsNewTaskPanelView ? 1 : 0;

    /// <summary>中右对话+Inspector 透明度（选中 AT=1，未选=0）。</summary>
    public double ConversationOpacity => IsConversationView ? 1 : 0;

    /// <summary>跟随模式开关（"视图"菜单勾选）。初始值来自配置文件，运行时切换为内存态（不写回配置）。</summary>
    public bool IsFollowModeEnabled
    {
        get => _isFollowModeEnabled;
        set
        {
            if (SetProperty(ref _isFollowModeEnabled, value))
                _followMode?.SetEnabled(value);
        }
    }

    /// <summary>主 agent 归档列表。</summary>
    public ObservableCollection<MainAgentArchiveItem> ArchiveItems { get; } = new();

    /// <summary>主界面状态消息（如"已保存，存档 ID: xxx"），仅在主界面显示，切换视图时自动清空。</summary>
    private string? _homeStatusMessage;
    public string? HomeStatusMessage
    {
        get => _homeStatusMessage;
        set => SetProperty(ref _homeStatusMessage, value);
    }

    public AgentTreeViewModel AgentTree { get; } = new();
    public InspectorViewModel Inspector { get; } = new();

    /// <summary>AT 栏 VM（上区激活 + 下区归档）。</summary>
    public AtPanelViewModel AtPanel { get; } = new();

    /// <summary>当前选中 AT 的对话列表（未选 AT 时返回空占位，供 axaml 绑定避免 null）。</summary>
    public ConversationListViewModel Conversation => _currentContext?.Conversation ?? EmptyConversation;

    /// <summary>空对话占位（未选 AT 时中右为合并面板，对话不可见，仅防 null 绑定）。</summary>
    private static readonly ConversationListViewModel EmptyConversation = new();

    /// <summary>当前选中 agent Id（只读，供 UI 层订阅做滚动记录保存/恢复）。所有切换路径（用户手动/跟随模式）统一维护。</summary>
    public Guid CurrentAgentId => _currentAgentId;

    public string InputText
    {
        get => _inputText;
        set
        {
            if (SetProperty(ref _inputText, value))
                RaisePropertyChanged(nameof(CanSubmit));
        }
    }

    /// <summary>上下文窗口占用量统计条文本（估算 token 量，每次请求后由 ContextStatsSignal 更新）。</summary>
    public string ContextStatsText
    {
        get => _contextStatsText;
        private set => SetProperty(ref _contextStatsText, value);
    }

    /// <summary>S8：当前选中 agent 是否繁忙（运行中）。由 AgentSelectedSignal 设置，FlowIdleSignal/FlowInterruptedSignal 清除。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
                RaisePropertyChanged(nameof(CanSubmit));
        }
    }

    /// <summary>S8：按钮固定显示"发送"（中断移到左栏）。</summary>
    public string SubmitButtonText => "发送";

    /// <summary>发送按钮启用态：非忙且（有输入 或 空输入可续跑——最后一条为 User/ToolCall）。</summary>
    public bool CanSubmit => !IsBusy && (!string.IsNullOrWhiteSpace(InputText) || Conversation.CanResume);

    public MainWindowViewModel()
    {
        // 选中节点变化 -> 转发到桥接门户（非编排，是输入转发）
        AgentTree.SelectedNodeChanged += OnSelectedNodeChanged;
    }

    /// <summary>选中节点变化：转发到桥接 SelectAgent 门户 + 记录 agentId + 编辑器切回监视器（S10 单选模型）。</summary>
    private void OnSelectedNodeChanged(AgentNodeViewModel? node)
    {
        // S10：切换 agent 节点 -> 清除模块/消息选中 + 编辑器切回监视器（取消）
        _selectedModule = null;
        _selectedChatItem = null;
        Inspector.SwitchToMonitor();

        if (node is null)
        {
            _currentArchiveId = null;
            _currentIsArchived = false;
            _currentIsSubAgent = false;
            IsBusy = false;
            _bridge?.SelectAgent(null, false, null);
            SetCurrentAgent(Guid.Empty);
        }
        else
        {
            _currentArchiveId = node.ArchiveId;
            _currentIsArchived = node.IsArchived;
            // grill/归档子agent激活：归档子 agent 判据 = DelegationTypeId 非空（主 agent 归档为空）。
            _currentIsSubAgent = node.IsArchived && !string.IsNullOrEmpty(node.DelegationTypeId);
            // S8：选中 agent 时查询状态设置 IsBusy（R1：暂停态视为可操作窗口，不置忙）
            IsBusy = !node.IsArchived && node.IsRunning && !node.IsPaused;
            _bridge?.SelectAgent(node.AgentId, node.IsArchived, node.ArchiveId);
            // 滚动记录键：归档节点无对话列表，置 Guid.Empty（不关联滚动记录）
            SetCurrentAgent(node.IsArchived ? Guid.Empty : node.AgentId);
        }
    }

    /// <summary>统一更新 CurrentAgentId（幂等，仅变化时通知），供用户手动 + 跟随模式 + 内核被动同步全路径复用。</summary>
    private void SetCurrentAgent(Guid id)
    {
        if (_currentAgentId != id)
        {
            _currentAgentId = id;
            RaisePropertyChanged(nameof(CurrentAgentId));
        }
    }

    /// <summary>重绑 CanSubmit 依赖的 Items 变化订阅（切换 AT 时 Conversation 换实例）。</summary>
    private void RebindCanSubmitSource()
    {
        var next = _currentContext?.Conversation;
        if (_canSubmitSource == next) return;
        if (_canSubmitSource is not null)
            _canSubmitSource.ItemsChanged -= OnConversationItemsChanged;
        _canSubmitSource = next;
        if (next is not null)
            next.ItemsChanged += OnConversationItemsChanged;
        RaisePropertyChanged(nameof(CanSubmit));
    }

    private void OnConversationItemsChanged() => RaisePropertyChanged(nameof(CanSubmit));

    /// <summary>保存主 agent 树（归档）。由 Inspector"保存"按钮调用。</summary>
    public void SaveMainAgent()
    {
        if (_bridge is null) return;
        var archiveId = _bridge.SaveMainAgent();
        if (archiveId is not null)
            Conversation.AddNotice($"已保存，存档 ID: {archiveId}");
        else
            Conversation.AddNotice("保存失败");
    }

    /// <summary>激活当前选中的归档 agent（R6 + grill/归档子agent激活 分流）。
    /// 归档主 agent：走 ActivateMainAgentArchive（替代读档）；归档子 agent：走 EmbedChildAgent（嵌入原父节点，空闲态）。
    /// 由 Inspector"激活"按钮调用。</summary>
    public void ActivateSelectedArchive()
    {
        if (_app is null || _currentArchiveId is null) return;

        // 归档子 agent：嵌入读档——读档重建 + 挂回原父节点（空闲态，不替代主 agent），自动选中展示上下文
        if (_currentIsSubAgent)
        {
            Agent? child;
            try
            {
                child = _app.EmbedChildAgent(_currentArchiveId);
            }
            catch (Exception)
            {
                child = null;
            }

            if (child is null || child.IsDestroyed)
            {
                Conversation.AddNotice("激活失败：找不到该归档对应的父 agent，或存档不存在。");
                return;
            }

            _bridge?.RefreshTree();
            // 激活后自动选中嵌入的子 agent（展示其对话上下文）
            _bridge?.SelectAgent(child.Id, false, null);
            return;
        }

        // 归档主 agent：激活 = 新增并存 AT（S1），创建上下文并自动选中（进入对话视图）
        ActivateArchiveById(_currentArchiveId);
    }

    /// <summary>选中对话条目：转发到桥接 SelectChatItem 门户，不再自动进入编辑器。需通过"编辑"按钮手动触发。</summary>
    public void SelectChatItem(ChatItemViewModel item)
    {
        // 单选互斥：选条目 -> 清除 agent 树选中视觉高亮（不动 CurrentAgentId/对话上下文）
        AgentTree.ClearSelectionVisual();

        _bridge?.SelectChatItem(item);

        // S10：选条目 -> 清除模块选中 + 记录当前选中条目
        _selectedModule = null;
        _selectedChatItem = item;
    }

    /// <summary>当前选中的消息条目（供"编辑"按钮入口，严格单选取消）。</summary>
    private ChatItemViewModel? _selectedChatItem;

    /// <summary>"编辑"按钮驱动：有 BuildId 且非 busy -> 进入条目编辑器。</summary>
    public void EditSelectedChatItem()
    {
        if (_bridge is null || _currentAgentId == Guid.Empty) return;
        if (_selectedChatItem?.BuildId is null || IsBusy) return;

        Inspector.BeginEntryEdit(_bridge, _currentAgentId, _selectedChatItem.BuildId, IsBusy);
    }

    /// <summary>"删除条目"按钮驱动：二次确认后按 BuildId 删除条目并刷新历史。</summary>
    public void DeleteSelectedChatItem()
    {
        if (_bridge is null || _currentAgentId == Guid.Empty) return;
        if (_selectedChatItem?.BuildId is null || IsBusy) return;

        _bridge.DeleteEntry(_currentAgentId, _selectedChatItem.BuildId);
        _bridge.RefreshCurrentHistory(_currentAgentId);
        Inspector.SwitchToMonitor();
    }

    /// <summary>选中可编辑模块（模块列表点击触发，S9/S10）。</summary>
    public void SelectModule(EditableModuleDto module)
    {
        if (_bridge is null || _currentAgentId == Guid.Empty) return;

        // S10：选模块 -> 清除条目选中状态（中栏列表清除高亮由 TwoWay 绑定处理）
        _selectedModule = module;

        Inspector.BeginModuleEdit(_bridge, _currentAgentId, module, IsBusy);
    }

    /// <summary>删除可删除模块（可删除模块列表点击触发，二次确认后执行）。删除后刷新列表防空引用。</summary>
    public void DeleteModule(DeletableModuleDto module)
    {
        if (_bridge is null || _currentAgentId == Guid.Empty) return;

        var result = _bridge.DeleteModule(_currentAgentId, module.ModuleTypeId);
        if (result.Success)
        {
            Inspector.SwitchToMonitor();
            // Q8：删除后刷新列表防空引用
            _bridge.RefreshCurrentAgent(_currentAgentId);
        }
        else
        {
            Inspector.ShowDeleteError(result.Error);
        }
    }

    /// <summary>当前选中的模块 DTO（S10 单选模型状态）。</summary>
    private EditableModuleDto? _selectedModule;

    /// <summary>主 VM 信号分发：AtId 分流——后台 AT 信号仅更新 AT 栏状态点，前台信号进入流程级处理。</summary>
    private void OnSignal(UiSignal signal)
    {
        // S7：AtId 分流。后台 AT（非当前选中）信号不打扰前台，仅刷新 AT 栏状态点。
        if (signal.AtId != Guid.Empty && signal.AtId != _selectedAtId)
        {
            RefreshAtItemState(signal.AtId);
            return;
        }

        switch (signal)
        {
            case AgentSelectedSignal sel:
                // 滚动记录键同步：SyncSelection（跟随模式/内核自动选中）不经 OnSelectedNodeChanged，此处统一更新 CurrentAgentId
                SetCurrentAgent(sel.IsArchived ? Guid.Empty : sel.AgentId);
                // per-AT 记忆：同步选中 agent 到当前上下文（切走再切回恢复原位）
                if (_currentContext is not null && !sel.IsArchived && sel.AgentId != Guid.Empty)
                    _currentContext.SelectedAgentId = sel.AgentId;
                // Role 切换检测基线：重置为当前选中 agent 的 RoleId（避免切换 agent 后误触发刷新）
                if (!sel.IsArchived && sel.AgentId != Guid.Empty)
                    _lastSelectedRoleId = _bridge?.GetAgentRoleId(sel.AgentId);
                else
                    _lastSelectedRoleId = null;
                // 上下文窗口占用量统计：切换 agent 后重置为占位（等该 agent 下次请求更新，避免显示旧值）
                ContextStatsText = "上下文 ≈ — tokens（估算）";
                break;
            case FlowIdleSignal idle:
                // FQ5：仅当前选中 agent 的 Idle 信号清除 IsBusy
                if (idle.AgentId == _currentAgentId)
                    IsBusy = false;
                break;
            case FlowPausedSignal paused:
                // R1：暂停 = 编辑安全窗口——仅当前选中 agent 清除 IsBusy（允许模块/对话历史编辑）
                if (paused.AgentId == _currentAgentId)
                    IsBusy = false;
                break;
            case AgentTreeChangedSignal:
                // R1：暂停/恢复/运行状态变化统一驱动 IsBusy 重算（覆盖恢复后重新运行、暂停后允许编辑等路径）
                if (_currentAgentId != Guid.Empty && !_currentIsArchived)
                {
                    var state = _bridge?.GetDisplayState(_currentAgentId);
                    IsBusy = (state is AgentNodeState.Active or AgentNodeState.WaitingHandles) && !(_bridge?.IsAgentPaused(_currentAgentId) ?? false);
                }
                // Role 切换检测（grill 对齐者 SwitchToImplementation 切 Role）：Role 变化 → 刷新对话 + Inspector。
                // 树名经 RebuildFromDto 已更新，但选中节点 NodeKey 不变 → SyncSelection 不触发 → SelectAgent/RefreshCurrentAgent 不调用 →
                // 对话/Inspector 仍显示对齐阶段旧内容。对比 _lastSelectedRoleId 检测变化并主动刷新。
                if (_currentAgentId != Guid.Empty && !_currentIsArchived)
                {
                    var roleId = _bridge?.GetAgentRoleId(_currentAgentId);
                    if (roleId is not null && roleId != _lastSelectedRoleId)
                    {
                        _lastSelectedRoleId = roleId;
                        _bridge?.RefreshCurrentAgent(_currentAgentId);
                    }
                }
                break;
            case FlowInterruptedSignal interrupted:
                // S8+FQ5：仅当前选中 agent 的中断信号处理
                if (interrupted.AgentId == _currentAgentId)
                {
                    IsBusy = false;
                    InputText = string.Empty; // S8：中断后清空输入框
                }
                break;
            case ContextStatsSignal stats:
                // 上下文窗口占用量统计：仅当前选中 agent 的统计信号更新统计条
                if (stats.AgentId == _currentAgentId)
                    ContextStatsText = FormatContextStats(stats.Stats);
                break;
        }
    }

    /// <summary>格式化上下文窗口统计条文本（token 量 + 消息数 + 工具数）。</summary>
    private static string FormatContextStats(ContextStatsDto stats)
    {
        if (stats.EstimatedTokens <= 0)
            return "上下文 ≈ — tokens（估算）";
        var tokens = stats.EstimatedTokens >= 1000
            ? $"{stats.EstimatedTokens / 1000.0:0.0}k"
            : stats.EstimatedTokens.ToString();
        return $"上下文 ≈ {tokens} tokens · {stats.MessageCount} 消息 · {stats.ToolCount} 工具（估算）";
    }

    // ═══════════════════════════════════════════════════════════
    //  AT 中心化：选中/切换/生命周期（S4-S7）
    // ═══════════════════════════════════════════════════════════

    /// <summary>刷新 AT 栏激活区条目状态点（经该 AT 桥接门户读运行态，反腐蚀层）。</summary>
    private void RefreshAtItemState(Guid atId)
    {
        var item = AtPanel.ActiveItems.FirstOrDefault(a => a.AtId == atId);
        if (item is null || _app is null) return;
        var bridge = _app.GetBridge(atId) as AvaloniaBridgeModule;
        if (bridge is null) return;
        item.State = bridge.GetDisplayState(atId);
    }

    /// <summary>刷新 AT 栏（上区激活 AT 从 OrangeApp.MainAgents + 下区归档 AT 从 index.json 填充）。</summary>
    public void RefreshAtPanel()
    {
        AtPanel.ActiveItems.Clear();
        AtPanel.ArchivedItems.Clear();
        if (_app is null) return;

        // 上区：激活 AT（主 agent AT；反思 agent 等内部派生 AT 不入栏——E 裁定）
        foreach (var agent in _app.MainAgents)
        {
            if (agent.IsDestroyed) continue;
            var roleName = RoleDefinitionRegistry.Get(agent.Role?.RoleId ?? "")?.Name
                ?? agent.Role?.RoleId ?? "主 Agent";
            var title = agent.GetModule<AtTitleModule>()?.Title;
            AtPanel.ActiveItems.Add(new AtItemViewModel
            {
                AtId = agent.Id,
                DisplayName = !string.IsNullOrEmpty(title) ? title! : roleName,
                AgentType = agent.Role?.RoleId ?? "",
                IsActive = true,
            });
        }

        // 下区：归档 AT（复用 ArchiveItems 数据源，排除已激活的 agentId——激活/归档两区互斥，
        // 防止归档条目激活后仍留在下区可被重复激活）
        var activeIds = _app.MainAgents.Where(a => !a.IsDestroyed).Select(a => a.Id).ToHashSet();
        foreach (var item in ArchiveItems)
        {
            if (activeIds.Contains(item.AgentId))
                continue;
            AtPanel.ArchivedItems.Add(new AtItemViewModel
            {
                AtId = item.AgentId,
                DisplayName = !string.IsNullOrEmpty(item.Title) ? item.Title : item.DisplayName,
                AgentType = item.AgentType,
                IsActive = false,
                LastArchivedAt = item.LastArchivedAt,
                LatestArchiveId = item.LatestArchiveId,
                IsAuto = item.IsAuto,
            });
        }
    }

    /// <summary>创建 per-AT 上下文（Conversation 订阅自身 bridge + 主 VM 订阅用于分流/AT 栏）。不 Start。</summary>
    private AtConversationContext CreateAtContext(Guid mainAgentId)
    {
        var bridge = (AvaloniaBridgeModule)_app!.GetBridge(mainAgentId)!;
        var ctx = new AtConversationContext(mainAgentId, bridge);
        ctx.Conversation.Initialize(bridge); // per-AT 对话隔离：订阅自己的 bridge
        bridge.SignalEmitted += OnSignal;    // 主 VM 订阅：AT 栏状态 + 前台分流
        _atContexts[mainAgentId] = ctx;
        return ctx;
    }

    /// <summary>选中 AT：切桥接 + 绑子 VM + 恢复 per-AT 记忆（草稿 + 选中 agent）。纯视图切换，不销毁其他 AT。</summary>
    public void SelectAt(Guid mainAgentId)
    {
        if (_app is null || !_atContexts.TryGetValue(mainAgentId, out var ctx)) return;

        // 已是当前选中 AT：无需重复切换（防重复订阅）
        if (_selectedAtId == mainAgentId && _bridge == ctx.Bridge)
            return;

        // 保存旧 context 草稿（切走前）
        if (_currentContext is not null && _currentContext != ctx)
            _currentContext.Draft = InputText;

        // 切桥接：先退订旧桥接（若切换到不同 AT）
        if (_bridge is not null && _bridge != ctx.Bridge)
            DetachFromBridge(_bridge);

        _bridge = ctx.Bridge;
        _currentContext = ctx;
        RebindCanSubmitSource();

        if (_selectedAtId != mainAgentId)
        {
            _selectedAtId = mainAgentId;
            _isEntryRoleList = false;
            RaiseViewModeChanged();
        }

        // 绑子 VM（AgentTree/Inspector 订阅当前桥接）+ 拉当前树快照
        AttachToBridge(ctx.Bridge);
        ctx.Bridge.RefreshTree();

        // 恢复草稿
        InputText = ctx.Draft;

        // 恢复选中 agent：per-AT 记忆（上次选中的 agent），否则主 agent
        var restoreAgentId = ctx.SelectedAgentId != Guid.Empty ? ctx.SelectedAgentId : mainAgentId;
        var targetAgent = AgentRegistry.Get(restoreAgentId);
        if (targetAgent is null || targetAgent.IsDestroyed)
            restoreAgentId = mainAgentId;
        ctx.Bridge.SelectAgent(restoreAgentId, false, null);

        // 刷新 AT 栏状态点
        RefreshAtItemState(mainAgentId);
    }

    /// <summary>返回 AT 栏（纯视图切换，不销毁当前 AT——R3/R6）。</summary>
    public void DeselectAt()
    {
        // 保存草稿
        if (_currentContext is not null)
            _currentContext.Draft = InputText;

        // 退订当前桥接（AgentTree/Inspector/跟随模式）
        if (_bridge is not null)
            DetachFromBridge(_bridge);

        _bridge = null;
        _currentContext = null;
        RebindCanSubmitSource();
        _selectedAtId = Guid.Empty;
        _isEntryRoleList = false;
        IsBusy = false;
        SetCurrentAgent(Guid.Empty);
        RaiseViewModeChanged();
    }

    /// <summary>销毁 AT 上下文（右键"销毁并归档"调用，S3 内核已归档+销毁，此处清理 UI 侧）。</summary>
    private void DestroyAtContext(Guid mainAgentId)
    {
        if (!_atContexts.TryGetValue(mainAgentId, out var ctx)) return;
        ctx.Conversation.Shutdown();
        ctx.Bridge.SignalEmitted -= OnSignal;
        _atContexts.Remove(mainAgentId);
    }

    /// <summary>右键"销毁并归档"：内核 stop+归档+销毁（S3），UI 清理 context + 若为当前选中则落未选态。</summary>
    public void DestroyAndArchiveAt(Guid mainAgentId)
    {
        if (_app is null) return;

        var wasSelected = _selectedAtId == mainAgentId;
        if (wasSelected)
            DeselectAt();

        _app.DestroyAgentTask(mainAgentId);
        DestroyAtContext(mainAgentId);
        RefreshArchiveList();
        RefreshAtPanel();
    }

    /// <summary>通知视图模式派生属性变化。</summary>
    private void RaiseViewModeChanged()
    {
        RaisePropertyChanged(nameof(IsConversationView));
        RaisePropertyChanged(nameof(IsNewTaskPanelView));
        RaisePropertyChanged(nameof(IsEntryRoleListView));
        RaisePropertyChanged(nameof(IsNewTaskButtonView));
        RaisePropertyChanged(nameof(Conversation));
        RaisePropertyChanged(nameof(AtPanelOpacity));
        RaisePropertyChanged(nameof(AgentTreeOpacity));
        RaisePropertyChanged(nameof(NewTaskPanelOpacity));
        RaisePropertyChanged(nameof(ConversationOpacity));
    }

    /// <summary>S8：中断指定 agent（由左栏中断按钮调用）。</summary>
    public void InterruptAgent(Guid agentId)
    {
        _bridge?.Interrupt(agentId);
    }

    /// <summary>R8：全局中止并归档（"立即退出"菜单）——根句柄同步 Stop + 写项目级归档目录。</summary>
    public void GlobalStop()
    {
        _bridge?.GlobalStop();
    }

    /// <summary>R8：全局异步中断并归档（"完成当前任务后退出"菜单）——根句柄 Prestop 后归档整树。</summary>
    public async Task GlobalPrestop()
    {
        if (_bridge is not null)
            await _bridge.GlobalPrestop();
    }

    /// <summary>R8：全部立即退出（"立即退出全部"菜单）——遍历所有 AT 全局 stop（同步中止，各 AT 空闲后内核自动归档，不销毁）。</summary>
    public void GlobalStopAll()
    {
        _app?.GlobalStopAll();
    }

    /// <summary>R8：全部完成后退出（"完成全部任务后退出"菜单）——遍历所有 AT 全局 prestop（异步无损失，兄弟 AT 并发，不销毁）。</summary>
    public async Task GlobalPrestopAll()
    {
        if (_app is not null)
            await _app.GlobalPrestopAll();
    }

    /// <summary>R8：单 agent Stop（agent 按钮，DTO CanStop 驱动）——仅可归档运行态显示。</summary>
    public void StopAgent(Guid agentId)
    {
        _bridge?.StopAgent(agentId);
    }

    /// <summary>R1：切换暂停/恢复（合并状态点按钮点击）。已暂停 → 恢复；运行中 → 暂停。级联传播由桥接门户承担。</summary>
    public void ToggleAgentPause(Guid agentId)
    {
        if (_bridge is null || agentId == Guid.Empty) return;
        if (_bridge.IsAgentPaused(agentId))
            _bridge.ResumeAgent(agentId);
        else
            _bridge.PauseAgent(agentId);
    }

    /// <summary>S8：提交消息（fire-and-forget）。空输入时走静默重试续跑（不写历史），非空走正常提交。</summary>
    public Task SubmitAsync(string text)
    {
        if (_bridge is null) return Task.CompletedTask;

        InputText = string.Empty;
        IsBusy = true;

        if (string.IsNullOrWhiteSpace(text))
            _bridge.RequestRetry(); // 无损续跑：不写对话历史
        else
            _bridge.Submit(text); // fire-and-forget

        return Task.CompletedTask;
    }

    /// <summary>初始化：存 app 引用 + 加载归档列表 + 订阅资产重载。不创建 agent、不启动桥接。</summary>
    public void Initialize(OrangeApp app)
    {
        _app = app;
        IsFollowModeEnabled = app.Config.EnableFollowMode; // 跟随模式默认来自配置（首次进入对话视图前确定）
        // 主通道新建/激活目标 AT 的默认桥接工厂（S2，2026-08-24）：MainAgentProvision 回调经此创建 Avalonia 桥接
        app.DefaultBridgeFactory = _ => new AvaloniaBridgeModule();
        RefreshArchiveList();
        RefreshAtPanel();
        RefreshEntryRoles();
        _app.Assets.AssetsReloaded += OnAssetsReloaded;
    }

    /// <summary>资产重载完成：刷新入口 Role 列表 + 归档列表。</summary>
    private void OnAssetsReloaded()
    {
        RefreshEntryRoles();
        RefreshArchiveList();
        RefreshAtPanel();
    }

    /// <summary>顶层菜单：重新加载资产（版本号校对 + 三级校验）。冲突时提示并回主界面（P5-UI-5 Q3 裁决）。</summary>
    public void ReloadAssets()
    {
        if (_app is null) return;
        var result = _app.Assets.Reload();
        if (result.NeedsRestart)
        {
            // 先回主界面（若在对话视图会归档并设"已保存"消息，随后覆盖为冲突提示）
            ReturnToHome();
            HomeStatusMessage = "资产版本冲突，需重启后重新加载。已返回主界面。";
        }
        else if (!result.Succeeded)
        {
            HomeStatusMessage = "资产重载存在问题：" + string.Join("；", result.Issues.Select(i => i.Message));
        }
        else
        {
            HomeStatusMessage = "资产已重新加载。";
            // m-10：停留对话视图时 Home 状态条不可见——对话区补一条可见提示
            if (IsConversationView)
                Conversation.AddNotice("资产已重新加载。");
        }
    }

    /// <summary>顶层菜单：打开资产包管理窗口（版本切换 / 资产包操作）。</summary>
    public void OpenAssetPackagesWindow(Window parentWindow)
    {
        if (_app is null) return;
        var vm = new AssetPackagesViewModel(_app, OnVersionSwitched);
        var window = new AssetPackagesWindow { DataContext = vm };
        window.ShowDialog(parentWindow);
    }

    /// <summary>顶层菜单：重新加载配置（仅主界面可用）。</summary>
    public void ReloadConfig()
    {
        if (_app is null) return;
        try { _app.ReloadConfig(); NotifyReload("配置已重新加载。"); }
        catch (Exception ex) { NotifyReload($"配置重载失败：{ex.Message}"); }
    }

    /// <summary>顶层菜单：重新加载 AI 服务（任意界面可用）。</summary>
    public void ReloadAiServices()
    {
        if (_app is null) return;
        try { _app.ReloadAiServices(); NotifyReload("AI 服务已重新加载。"); }
        catch (Exception ex) { NotifyReload($"AI 服务重载失败：{ex.Message}"); }
    }

    /// <summary>顶层菜单：打开配置文件编辑面板（仅主界面可用）。</summary>
    public void OpenConfigEditWindow(Window parentWindow)
    {
        if (_app is null) return;
        var window = new ConfigEditWindow(_app, NotifyReload);
        window.ShowDialog(parentWindow);
    }

    /// <summary>顶层菜单：打开 AI 服务配置面板（任意界面可用）。</summary>
    public void OpenAiServiceConfigWindow(Window parentWindow)
    {
        if (_app is null) return;
        var vm = new AiServiceConfigViewModel(_app);
        var window = new AiServiceConfigWindow { DataContext = vm };
        window.ShowDialog(parentWindow);
    }

    /// <summary>重载结果提示：主界面写状态消息，对话视图追加 notice。</summary>
    private void NotifyReload(string message)
    {
        if (IsConversationView)
            Conversation.AddNotice(message);
        else
            HomeStatusMessage = message;
    }

    /// <summary>版本切换成功回调：提示 + 回主界面重建 agent（P5-UI-5 Q2 裁决）。</summary>
    private void OnVersionSwitched(string versionId)
    {
        HomeStatusMessage = $"版本已切换为 {versionId}，请重新创建 Agent 开始工作。";
        ReturnToHome();
    }

    /// <summary>
    /// 解析反思目标（顶部"优化"→"反思..."第一步，仅对话视图可用）：
    /// - 选中归档节点（有 ArchiveId）→ 返回该归档（IsMainAgent=false）
    /// - 选中当前主 agent（活跃/空闲）→ 返回主 agent 标记（IsMainAgent=true；保存归档延迟到确认后 StartReflection，优先于"已有归档"）
    /// - 选中其他 agent（含活跃空闲态已汇报归档子 agent）→ 查归档存档 ID（TryGetChildArchiveId），有则反思该归档，无则提示"未归档"
    /// - 未选中 → 提示
    /// 返回 null 表示无有效目标（原因已提示）。
    /// </summary>
    public ReflectionTarget? ResolveReflectionTarget()
    {
        if (_app is null) return null;

        // 1) 选中归档节点 → 反思该归档
        if (!string.IsNullOrEmpty(_currentArchiveId))
            return new ReflectionTarget(IsMainAgent: false, ArchiveId: _currentArchiveId);

        // 2) 选中当前主 agent（活跃/空闲）→ 确认后保存归档再反思（优先于"已有归档"分支，保证反思内容含最新状态）
        if (_currentAgentId != Guid.Empty && _currentAgentId == _selectedAtId)
        {
            if (_bridge is null)
            {
                Conversation.AddNotice("无活动桥接，无法保存归档。");
                return null;
            }
            return new ReflectionTarget(IsMainAgent: true, ArchiveId: null);
        }

        // 3) 选中其他 agent（含活跃空闲态已汇报归档子 agent）→ 查归档存档 ID
        if (_currentAgentId != Guid.Empty)
        {
            var archiveId = _app.TryGetChildArchiveId(_currentAgentId);
            if (!string.IsNullOrEmpty(archiveId))
                return new ReflectionTarget(IsMainAgent: false, ArchiveId: archiveId);

            Conversation.AddNotice("该节点未归档：请选中主 agent 或已归档节点再发起反思。");
            return null;
        }

        // 4) 未选中
        Conversation.AddNotice("请先选中一个 Agent 或归档节点，再发起反思。");
        return null;
    }

    /// <summary>
    /// 从解析的目标发起反思（第二步，用户已在反馈窗口确认）：
    /// 主 agent 分支在此才保存归档（取消弹窗则不保存、无副作用）；
    /// questionPrompt 为用户反馈合成的问题提示（可 null），经启动信号注入帮助反思者聚焦。
    /// </summary>
    public void StartReflection(ReflectionTarget target, string? questionPrompt)
    {
        if (_app is null || target is null) return;

        var archiveId = target.ArchiveId;
        if (target.IsMainAgent)
        {
            archiveId = _bridge?.SaveMainAgent();
            if (archiveId is null)
            {
                Conversation.AddNotice("保存归档失败，无法发起反思。");
                return;
            }
        }

        if (archiveId is null)
        {
            Conversation.AddNotice("反思目标无效：未指定归档。");
            return;
        }

        var agent = _app.StartReflection(archiveId, questionPrompt);
        if (agent is not null)
            Conversation.AddNotice("反思已启动：正在从归档生成反思 agent，审视并优化提示词片段（含您的反馈），完成后自动销毁（不归档）。");
        else
            Conversation.AddNotice("反思启动失败：无法从该归档生成反思 agent。");
    }

    /// <summary>刷新归档列表（从 OrangeApp 拉取）。</summary>
    public void RefreshArchiveList()
    {
        ArchiveItems.Clear();
        if (_app is null) return;
        foreach (var entry in _app.GetMainAgentArchives())
        {
            ArchiveItems.Add(new MainAgentArchiveItem
            {
                AgentId = entry.AgentId,
                DisplayName = entry.DisplayName,
                Title = entry.Title,
                AgentType = entry.AgentType,
                LastArchivedAt = entry.LastArchivedAt,
                LatestArchiveId = entry.LatestArchiveId,
                IsAuto = entry.IsAuto,
            });
        }
    }

    /// <summary>进入入口 Role 列表态（新建任务面板原地切换，进入前刷新入口 Role 列表）。</summary>
    public void ShowNewAgentMenu()
    {
        RefreshEntryRoles();
        _isEntryRoleList = true;
        RaiseViewModeChanged();
    }

    /// <summary>从入口 Role 列表返回新建任务按钮态。</summary>
    public void BackToHomeFromNewMenu()
    {
        _isEntryRoleList = false;
        RaiseViewModeChanged();
    }

    /// <summary>返回 AT 栏（纯视图切换，不销毁当前 AT——R3/R6 替代旧的"返回=归档+销毁"语义）。</summary>
    public void ReturnToHome()
    {
        DeselectAt();
    }

    /// <summary>查看归档（打开归档查看器，不激活运行）。</summary>
    /// <summary>查看归档 AT（打开归档查看器只读浏览）。</summary>
    public void ViewArchivedAt(AtItemViewModel item, Window parentWindow)
    {
        if (_app is null) return;

        var archiveId = item.LatestArchiveId;
        if (string.IsNullOrEmpty(archiveId)) return;

        OpenArchiveViewer(archiveId, parentWindow);
    }

    /// <summary>S7/R4：点击"打开归档"按钮：弹出 OpenFileDialog 选择存档文件 -> 打开归档查看器。</summary>
    public async Task OpenArchiveForView(Window parentWindow)
    {
        if (_app is null) return;

        var files = await parentWindow.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择归档文件",
            FileTypeFilter = new[] { new FilePickerFileType("归档文件") { Patterns = new[] { "*.json" } } },
            AllowMultiple = false,
        });

        if (files.Count == 0) return;

        // 从文件路径解析 archiveId：文件名=版本号，父目录名=agentId(GUID)
        var path = files[0].Path.LocalPath;
        var fileName = Path.GetFileNameWithoutExtension(path);
        if (!int.TryParse(fileName, out var version)) return;
        var dirName = Path.GetFileName(Path.GetDirectoryName(path));
        if (!Guid.TryParse(dirName, out var agentId)) return;

        var archiveId = $"{agentId}#{version}";
        OpenArchiveViewer(archiveId, parentWindow);
    }

    /// <summary>打开归档查看器窗口（共用逻辑）。</summary>
    private void OpenArchiveViewer(string archiveId, Window parentWindow)
    {
        if (_app is null) return;

        // 关闭已有查看器
        _archiveViewerWindow?.Close();

        // 创建归档查看器 VM
        var vm = new ArchiveViewerViewModel(_app, archiveId, onActivate: id =>
        {
            if (_app is null) return;
            // 激活 = 新增并存 AT + 自动选中（进入对话视图）
            ActivateArchiveById(id);
            // 关闭归档查看器窗口
            _archiveViewerWindow?.Close();
        });
        var window = new ArchiveViewerWindow { DataContext = vm };
        _archiveViewer = vm;
        _archiveViewerWindow = window;
        window.Closed += (_, _) =>
        {
            _archiveViewer = null;
            _archiveViewerWindow = null;
        };
        window.Show(parentWindow);
    }

    /// <summary>激活归档（激活读档进入对话视图——多 AT 下新增并存 + 自动选中）。</summary>
    /// <summary>激活归档 AT（激活读档 + 自动选中，进入对话视图）。</summary>
    public void ActivateArchivedAt(AtItemViewModel item)
    {
        if (_app is null) return;
        var archiveId = item.LatestArchiveId;
        if (string.IsNullOrEmpty(archiveId)) return;

        ActivateArchiveById(archiveId);
    }

    /// <summary>按归档 ID 激活：新增并存 AT + 创建 per-AT 上下文 + 自动选中（进入对话视图）。</summary>
    private void ActivateArchiveById(string archiveId)
    {
        if (_app is null) return;

        Agent newAgent;
        try
        {
            // ActivateMainAgentArchive 内部完成 LoadMainAgent + Bridge.Start（多 AT 并存，不 Shutdown 其他）；
            // 已激活的归档直接返回已有实例（防重复激活）
            newAgent = _app.ActivateMainAgentArchive(archiveId, _ => new AvaloniaBridgeModule(), _cts.Token);
        }
        catch (Exception)
        {
            return;
        }

        // 防重复：该 AT 已有 context（重复激活返回的已有实例）则直接选中，不重复建 context/重复订阅
        if (_atContexts.TryGetValue(newAgent.Id, out _))
        {
            RefreshAtPanel();
            SelectAt(newAgent.Id);
            return;
        }

        CreateAtContext(newAgent.Id);
        RefreshArchiveList();
        RefreshAtPanel();
        SelectAt(newAgent.Id);
    }

    /// <summary>删除归档。</summary>
    /// <summary>删除归档 AT（删除归档目录 + index 条目 + 刷新 AT 栏）。</summary>
    public void DeleteArchivedAt(AtItemViewModel item)
    {
        if (_app is null) return;
        var success = _app.DeleteMainAgentArchive(item.AtId);
        if (success)
        {
            RefreshArchiveList();
            RefreshAtPanel();
        }
    }

    /// <summary>入口 Role 列表（新建 Agent 菜单，来自激活版本 manifest.EntryRoles）。</summary>
    public ObservableCollection<EntryRoleItem> EntryRoleItems { get; } = new();

    /// <summary>
    /// 刷新入口 Role 列表（从激活版本入口 Role 拉取，含 P5-UI-3 描述的取首行 # 标题）。
    /// 由 ShowNewAgentMenu 进入前调用 + 订阅 AssetsReloaded 自动刷新。
    /// </summary>
    public void RefreshEntryRoles()
    {
        EntryRoleItems.Clear();
        if (_app is null) return;
        foreach (var role in _app.Assets.EntryRoles)
        {
            EntryRoleItems.Add(new EntryRoleItem
            {
                RoleId = role.RoleId,
                Name = role.Name,
                Description = ExtractTitleFromPrompt(role.PromptText),
            });
        }
    }

    /// <summary>P5-UI-3：取提示词首行 # 标题（去 #/空白）；首行非 # 回退空串。</summary>
    private static string ExtractTitleFromPrompt(string promptText)
    {
        if (string.IsNullOrWhiteSpace(promptText))
            return "";
        var firstLine = promptText.Split('\n').FirstOrDefault()?.Trim() ?? "";
        return firstLine.StartsWith('#')
            ? firstLine.TrimStart('#').Trim()
            : "";
    }

    /// <summary>新建任务选择入口 Role：创建主 Agent + AT + 桥接，创建 per-AT 上下文并自动选中（进入对话视图）。</summary>
    public void SelectEntryRole(string roleId)
    {
        if (_app is null) return;
        // m-13：Get 返回 null（资产重载后 Role 可能已移除）不再抛异常直达 UI
        var roleDef = RoleDefinitionRegistry.Get(roleId);
        if (roleDef is null)
        {
            HomeStatusMessage = $"入口 Role '{roleId}' 已不存在，请刷新后重试。";
            return;
        }

        // 创建主 agent + AT + 桥接（S1 已可重入并存）
        var agent = _app.CreateMainAgent(
            roleDefinitionId: roleDef.RoleId,
            bridgeFactory: _ => new AvaloniaBridgeModule());

        // 创建 per-AT 上下文 + 启动该 AT 流程
        var ctx = CreateAtContext(agent.Id);
        ctx.Bridge.Start(_cts.Token);
        ctx.Bridge.RefreshTree();

        // 刷新 AT 栏（新 AT 入上区）
        RefreshAtPanel();

        // 选中新 AT（进入对话视图）
        SelectAt(agent.Id);
    }

    /// <summary>将子 VM（AgentTree/Inspector）订阅到当前桥接（不含 Conversation——它在 CreateAtContext 已订阅自身 bridge）。</summary>
    private void AttachToBridge(AvaloniaBridgeModule bridge)
    {
        AgentTree.Initialize(bridge);
        Inspector.Initialize(bridge);

        // 跟随模式：进入对话视图创建控制器（与选中 AT 主 agent 绑定），启用时立即聚焦当前活跃委托链
        if (_app?.GetMainAgent(_selectedAtId) is { } mainAgent)
        {
            _followMode?.Dispose();
            _followMode = new FollowModeController(AgentTree, mainAgent);
            _followMode.SetEnabled(IsFollowModeEnabled);
        }
    }

    /// <summary>退订当前桥接（AgentTree/Inspector/跟随模式）。切换 AT 或返回 AT 栏时调用；主 VM OnSignal 订阅在 AT 创建/销毁时管理。</summary>
    private void DetachFromBridge(AvaloniaBridgeModule bridge)
    {
        _followMode?.Dispose();
        _followMode = null;
        AgentTree.Shutdown();
        Inspector.Shutdown();
    }

    public void Shutdown()
    {
        _followMode?.Dispose();
        _followMode = null;
        AgentTree.Shutdown();
        Inspector.Shutdown();

        // 清理所有 AT 上下文（Conversation + 主 VM 信号订阅）
        foreach (var ctx in _atContexts.Values)
        {
            ctx.Conversation.Shutdown();
            ctx.Bridge.SignalEmitted -= OnSignal;
        }
        _atContexts.Clear();
        _currentContext = null;
        RebindCanSubmitSource();
        _bridge = null;

        // m-12：对称取消 AssetsReloaded 订阅（Initialize 中 +=），避免应用存活期内重复订阅/泄漏
        if (_app is not null)
            _app.Assets.AssetsReloaded -= OnAssetsReloaded;
        _cts.Cancel();
        _app?.Shutdown();
    }
}

/// <summary>主 agent 归档列表项 DTO（UI 层）。</summary>
public sealed class MainAgentArchiveItem
{
    public Guid AgentId { get; init; }
    public string DisplayName { get; init; } = "";
    public string Title { get; init; } = "";
    public string AgentType { get; init; } = "";
    public DateTimeOffset LastArchivedAt { get; init; }
    public string LatestArchiveId { get; init; } = "";
    /// <summary>最新版本是否为自动存档（UI 显示「自动」徽标）。</summary>
    public bool IsAuto { get; init; }
}

/// <summary>新建 Agent 菜单入口 Role 项 DTO（UI 层，来自激活版本 manifest.EntryRoles）。</summary>
public sealed class EntryRoleItem
{
    public string RoleId { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
}

// ═══════════════════════════════════════════════════════════════════════════════
//  AgentTreeViewModel（左栏--agent 树，仅消费 AgentTreeNodeDto）
// ═══════════════════════════════════════════════════════════════════════════════

/// <summary>左栏 agent 树 ViewModel。仅消费 AgentTreeChangedSignal 渲染，不读内核。
/// 选中变化通知主 VM（主 VM 调门户 SelectAgent，非编排）。</summary>
public sealed class AgentTreeViewModel : ViewModelBase
{
    private AvaloniaBridgeModule? _bridge;

    public ObservableCollection<AgentNodeViewModel> Nodes { get; } = new();

    private AgentNodeViewModel? _selectedNode;
    public AgentNodeViewModel? SelectedNode
    {
        get => _selectedNode;
        set
        {
            var old = _selectedNode;
            if (SetProperty(ref _selectedNode, value))
            {
                // 用户/内核主动选中 agent 节点：清除"用户主动清选中"标志（后续树重建恢复自动选中首根行为）
                if (value is not null)
                    _selectionClearedByUser = false;
                if (old is not null)
                    old.IsSelected = false;
                if (_selectedNode is not null)
                    _selectedNode.IsSelected = true;
                SelectedNodeChanged?.Invoke(value);
            }
        }
    }

    /// <summary>用户是否曾主动清除树选中（点击对话条目触发单选互斥）。true 时树重建不自动选中首根，防止高亮复活。</summary>
    private bool _selectionClearedByUser;

    /// <summary>
    /// 单选互斥：清除 agent 树选中视觉高亮（清 IsSelected + SelectedNode=null）。
    /// 不触发 SelectedNodeChanged、不动 CurrentAgentId/对话上下文——清选中与清上下文解耦。
    /// </summary>
    public void ClearSelectionVisual()
    {
        if (_selectedNode is not null)
            _selectedNode.IsSelected = false;
        _selectionClearedByUser = true;
        _selectedNode = null;
        RaisePropertyChanged(nameof(SelectedNode));
    }

    /// <summary>选中节点变化通知（传整个节点，含活跃/归档信息）。</summary>
    public event Action<AgentNodeViewModel?>? SelectedNodeChanged;

    public void Initialize(AvaloniaBridgeModule bridge)
    {
        _bridge = bridge;
        bridge.SignalEmitted += OnSignal;
    }

    public void Shutdown()
    {
        // CS0070：事件不可经 null 条件运算符访问——改为显式判空
        if (_bridge is not null)
            _bridge.SignalEmitted -= OnSignal;
    }

    private void OnSignal(UiSignal signal)
    {
        switch (signal)
        {
            case AgentTreeChangedSignal treeSignal:
                RebuildFromDto(treeSignal.RootNodes);
                break;
            case AgentSelectedSignal sel:
                SyncSelection(sel);
                break;
        }
    }

    /// <summary>从 DTO 树重建 Nodes 并尝试恢复选中与展开状态。</summary>
    private void RebuildFromDto(IReadOnlyList<AgentTreeNodeDto> rootNodes)
    {
        var selectedKey = _selectedNode?.NodeKey;

        // 重建前收集旧节点状态（按 NodeKey 索引）
        var oldStates = new Dictionary<string, (bool IsExpanded, bool IsSelected)>();
        foreach (var root in Nodes)
            CollectNodeStates(root, oldStates);

        Nodes.Clear();
        AgentNodeViewModel? newSelected = null;

        foreach (var rootDto in rootNodes)
        {
            var node = BuildNodeFromDto(rootDto, selectedKey, ref newSelected, oldStates);
            Nodes.Add(node);
        }

        // 首次无选中：自动选中第一个根节点（主 agent）。
        // 单选互斥：用户主动清过选中（_selectionClearedByUser）时不自动选中，防止高亮复活。
        if (newSelected is null && Nodes.Count > 0 && !_selectionClearedByUser)
            newSelected = Nodes[0];

        // 标记选中节点的 IsSelected
        if (newSelected is not null)
            newSelected.IsSelected = true;

        // 仅在选中节点实际变化时触发通知（避免每次重建引发对话列表重载）
        var oldSelected = _selectedNode;
        _selectedNode = newSelected;
        RaisePropertyChanged(nameof(SelectedNode));
        if (newSelected?.NodeKey != oldSelected?.NodeKey)
            SelectedNodeChanged?.Invoke(newSelected);
    }

    private static AgentNodeViewModel BuildNodeFromDto(
        AgentTreeNodeDto dto, string? selectedKey, ref AgentNodeViewModel? newSelected,
        Dictionary<string, (bool IsExpanded, bool IsSelected)> oldStates)
    {
        AgentNodeViewModel node;
        if (dto.IsArchived)
        {
            node = new AgentNodeViewModel(dto.AgentId, dto.ArchiveId!, dto.DisplayName,
                isArchived: true, hasReport: dto.HasReport, reportTypeId: dto.ReportTypeId,
                delegationTypeId: dto.DelegationTypeId, archiveReason: dto.ArchiveReason);
        }
        else
        {
            node = new AgentNodeViewModel(dto.AgentId, dto.DisplayName, dto.State, dto.IsTempAgent);
            node.HasActiveInternalDelegation = dto.HasActiveInternalDelegation;
            node.CanStop = dto.CanStop; // R8：单 agent Stop 可用性（桥接层判定传导）
            node.IsPaused = dto.IsPaused; // R1：暂停态（编辑安全窗口，桥接层判定传导）
        }

        // 按 NodeKey 恢复旧状态；新节点默认展开
        if (oldStates.TryGetValue(node.NodeKey, out var oldState))
        {
            node.IsExpanded = oldState.IsExpanded;
            node.IsSelected = oldState.IsSelected;
        }
        else
        {
            node.IsExpanded = true;
        }

        if (selectedKey is not null && node.NodeKey == selectedKey)
            newSelected = node;

        foreach (var childDto in dto.Children)
        {
            var childNode = BuildNodeFromDto(childDto, selectedKey, ref newSelected, oldStates);
            childNode.Parent = node;
            node.Children.Add(childNode);
        }

        // FQ4：Children 填充完毕后通知 IsInDelegation/CanInterrupt 刷新（父节点先创建时 Children 为空）
        node.RefreshComputedProperties();

        return node;
    }

    /// <summary>递归收集节点状态（按 NodeKey 索引），供重建时恢复。</summary>
    private static void CollectNodeStates(AgentNodeViewModel node,
        Dictionary<string, (bool IsExpanded, bool IsSelected)> states)
    {
        states[node.NodeKey] = (node.IsExpanded, node.IsSelected);
        foreach (var child in node.Children)
            CollectNodeStates(child, states);
    }

    /// <summary>AgentSelectedSignal 到达时同步选中（不触发 SelectedNodeChanged，避免回环）。</summary>
    private void SyncSelection(AgentSelectedSignal sel)
    {
        var targetKey = sel.IsArchived ? sel.ArchiveId : sel.AgentId.ToString("N");
        var match = FindNodeByKey(Nodes, targetKey);
        if (match is not null && match != _selectedNode)
        {
            // 内核选中 agent：清除"用户主动清选中"标志（后续树重建恢复自动选中行为）
            _selectionClearedByUser = false;
            if (_selectedNode is not null)
                _selectedNode.IsSelected = false;
            _selectedNode = match;
            match.IsSelected = true;
            RaisePropertyChanged(nameof(SelectedNode));
        }
    }

    private static AgentNodeViewModel? FindNodeByKey(IEnumerable<AgentNodeViewModel> nodes, string? key)
    {
        if (key is null) return null;
        foreach (var node in nodes)
        {
            if (node.NodeKey == key)
                return node;
            var found = FindNodeByKey(node.Children, key);
            if (found is not null)
                return found;
        }
        return null;
    }

    /// <summary>按 agent Id 选中节点（跟随模式用）。经 SelectedNode setter 触发 SelectedNodeChanged（走主 VM → SelectAgent 完整链路）。</summary>
    public void SelectNode(Guid agentId)
    {
        var match = FindNodeByKey(Nodes, agentId.ToString("N"));
        if (match is not null)
            SelectedNode = match;
    }

    /// <summary>按 agent Id 展开到节点（跟随模式用）：沿父链展开所有祖先节点，确保树中可见。</summary>
    public void ExpandPathTo(Guid agentId)
    {
        var match = FindNodeByKey(Nodes, agentId.ToString("N"));
        for (var cur = match?.Parent; cur is not null; cur = cur.Parent)
            cur.IsExpanded = true;
    }
}

/// <summary>agent 树节点 VM。支持活跃 agent 和归档 agent 两种形态。</summary>
public sealed class AgentNodeViewModel : ViewModelBase
{
    /// <summary>原始 Agent Id（活跃/归档均持有）。</summary>
    public Guid AgentId { get; }

    /// <summary>归档 Id（仅归档节点非空）。</summary>
    public string? ArchiveId { get; }

    /// <summary>显示名。</summary>
    public string DisplayName { get; }

    /// <summary>是否为归档节点。</summary>
    public bool IsArchived { get; }

    /// <summary>是否有汇报（归档节点）。</summary>
    public bool HasReport { get; }

    /// <summary>汇报类型 Id（归档节点）。</summary>
    public string? ReportTypeId { get; }

    /// <summary>委托类型 Id（归档节点）。</summary>
    public string? DelegationTypeId { get; }

    /// <summary>是否为临时 agent（grill 解答者/验收者）——不允许直接中止（R3），中断按钮永不显示。</summary>
    public bool IsTempAgent { get; }

    /// <summary>节点状态（S6/R2：Active/Idle/Archived）。支持运行时变化，变化时通知 UI。</summary>
    public AgentNodeState State
    {
        get => _state;
        internal set
        {
            if (SetProperty(ref _state, value))
            {
                RaisePropertyChanged(nameof(IsActive));
                RaisePropertyChanged(nameof(IsWaitingHandles));
                RaisePropertyChanged(nameof(IsRunning));
                RaisePropertyChanged(nameof(IsIdle));
                RaisePropertyChanged(nameof(IsArchivedInterrupted));
                RaisePropertyChanged(nameof(IsArchivedReported));
                RaisePropertyChanged(nameof(IsInDelegation)); // S6
                RaisePropertyChanged(nameof(CanInterrupt));   // S6
                RaisePropertyChanged(nameof(CanStop));        // R8
                RaisePropertyChanged(nameof(ShowStatusDot));  // R1 合并状态点+暂停按钮
                RaisePropertyChanged(nameof(ShowPauseGlyph));
                RaisePropertyChanged(nameof(CanPauseInteract));
            }
        }
    }
    private AgentNodeState _state;

    /// <summary>归档原因（S6/R3：仅归档节点非空）。</summary>
    public ArchiveReasonKind? ArchiveReason { get; }

    /// <summary>是否为活跃态（供 axaml 圆点指示器样式绑定）。</summary>
    public bool IsActive => State == AgentNodeState.Active;

    /// <summary>是否等待句柄（供 axaml 圆点常亮样式绑定）。</summary>
    public bool IsWaitingHandles => State == AgentNodeState.WaitingHandles;

    /// <summary>是否运行中（活跃或等待句柄）——逻辑判定用，区别于纯视觉的 IsActive。</summary>
    public bool IsRunning => State is AgentNodeState.Active or AgentNodeState.WaitingHandles;

    /// <summary>是否为空闲态（供 axaml 样式绑定）。</summary>
    public bool IsIdle => State == AgentNodeState.Idle;

    /// <summary>S6：是否在委托中（有运行中子节点 或 有活跃内部委托）。父 agent 委托中时中断按钮禁用。</summary>
    public bool IsInDelegation => Children.Any(c => c.IsRunning) || HasActiveInternalDelegation;

    /// <summary>
    /// 是否有活跃的内部委托（InternalDelegation--同一 agent 内切换 role 执行，不创建子 agent）。
    /// 由 DTO 树重建时填充。内部委托进行中时父 agent 不可有效中断（软取消不退出循环）。
    /// </summary>
    public bool HasActiveInternalDelegation
    {
        get => _hasActiveInternalDelegation;
        internal set
        {
            if (SetProperty(ref _hasActiveInternalDelegation, value))
            {
                RaisePropertyChanged(nameof(IsInDelegation));
                RaisePropertyChanged(nameof(CanInterrupt));
            }
        }
    }
    private bool _hasActiveInternalDelegation;

    /// <summary>
    /// S6+R3：是否可中断（Active 态且非委托中且非临时 agent）。
    /// 临时 agent（grill 解答者/验收者）恒不可中断，中断按钮永不显示。
    /// </summary>
    public bool CanInterrupt => IsRunning && !IsInDelegation && !IsTempAgent;

    /// <summary>
    /// R8：单 agent Stop 可用性（DTO CanStop 传导）——仅可归档运行态（管理器无 agent 句柄 + Running）显示 Stop 按钮。
    /// 桥接层判定后经 DTO 传导（反腐蚀层，ADR 0034），VM 只消费。
    /// </summary>
    public bool CanStop
    {
        get => _canStop;
        internal set => SetProperty(ref _canStop, value);
    }
    private bool _canStop;

    /// <summary>
    /// R1：是否处于暂停态（DTO IsPaused 传导）。暂停 = 编辑安全窗口，状态点合并按钮显示恢复图标 ▶。
    /// 暂停时 State 仍为 Active（内核 PausedStep 非空闲），仅以本标志区分。
    /// </summary>
    public bool IsPaused
    {
        get => _isPaused;
        internal set
        {
            if (SetProperty(ref _isPaused, value))
            {
                RaisePropertyChanged(nameof(ShowStatusDot));
                RaisePropertyChanged(nameof(ShowPauseGlyph));
                RaisePropertyChanged(nameof(ShowResumeGlyph));
            }
        }
    }
    private bool _isPaused;

    /// <summary>R1：鼠标是否悬停在合并按钮上（code-behind PointerEntered/Exited 设置）。悬停时运行中 agent 显示暂停图标 ‖。</summary>
    public bool IsHovering
    {
        get => _isHovering;
        internal set
        {
            if (SetProperty(ref _isHovering, value))
            {
                RaisePropertyChanged(nameof(ShowStatusDot));
                RaisePropertyChanged(nameof(ShowPauseGlyph));
            }
        }
    }
    private bool _isHovering;

    /// <summary>R1：显示状态圆点（运行中未悬停 / 空闲 / 归档）。悬停切换为 ‖，暂停切换为 ▶。</summary>
    public bool ShowStatusDot => !IsPaused && !(IsRunning && IsHovering);

    /// <summary>R1：显示暂停图标（仅运行中悬停，提示可暂停）。</summary>
    public bool ShowPauseGlyph => IsRunning && !IsPaused && IsHovering;

    /// <summary>R1：显示恢复图标（仅暂停态，点击恢复）。</summary>
    public bool ShowResumeGlyph => IsPaused && !IsArchived;

    /// <summary>R1：合并按钮可交互（运行中/暂停态；空闲/归档为纯状态点，不响应）。</summary>
    public bool CanPauseInteract => IsRunning;

    /// <summary>FQ4：树重建后刷新计算属性通知（Children 填充后由父节点调用）。</summary>
    public void RefreshComputedProperties()
    {
        RaisePropertyChanged(nameof(IsInDelegation));
        RaisePropertyChanged(nameof(CanInterrupt));
        RaisePropertyChanged(nameof(CanStop)); // R8
        RaisePropertyChanged(nameof(HasActiveInternalDelegation));
    }

    /// <summary>是否为运行时中断归档（供 axaml 样式绑定）。</summary>
    public bool IsArchivedInterrupted => IsArchived && ArchiveReason == ArchiveReasonKind.RuntimeInterrupted;

    /// <summary>是否为完成汇报归档（供 axaml 样式绑定）。</summary>
    public bool IsArchivedReported => IsArchived && ArchiveReason == ArchiveReasonKind.ReportSubmitted;

    /// <summary>是否为归档主 agent（无父委托，可激活）。归档节点 AgentId==Guid.Empty 表示递归归档子节点，不可激活。</summary>
    public bool IsActivatableArchive => IsArchived && AgentId != Guid.Empty;

    /// <summary>节点唯一键（用于选中恢复：活跃用 agentId，归档用 archiveId；归档 archiveId 缺失时回退 agentId 防 null key）。</summary>
    public string NodeKey => IsArchived ? (ArchiveId ?? $"archived-{AgentId:N}") : AgentId.ToString("N");

    /// <summary>父节点引用（树重建时设置，供跟随模式展开祖先链）。</summary>
    public AgentNodeViewModel? Parent { get; internal set; }

    public ObservableCollection<AgentNodeViewModel> Children { get; } = new();

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    /// <summary>节点展开状态（双向绑定 TreeViewItem.IsExpanded）。</summary>
    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    /// <summary>活跃 agent 节点构造。</summary>
    public AgentNodeViewModel(Guid agentId, string displayName, AgentNodeState state = AgentNodeState.Idle,
        bool isTempAgent = false)
    {
        AgentId = agentId;
        ArchiveId = null;
        DisplayName = displayName;
        IsArchived = false;
        IsTempAgent = isTempAgent;
        State = state;
    }

    /// <summary>归档 agent 节点构造。</summary>
    public AgentNodeViewModel(Guid agentId, string archiveId, string displayName,
        bool isArchived, bool hasReport, string? reportTypeId, string? delegationTypeId,
        ArchiveReasonKind? archiveReason = null)
    {
        AgentId = agentId;
        ArchiveId = archiveId;
        DisplayName = displayName;
        IsArchived = isArchived;
        HasReport = hasReport;
        ReportTypeId = reportTypeId;
        DelegationTypeId = delegationTypeId;
        State = AgentNodeState.Archived;
        ArchiveReason = archiveReason;
    }
}

// ═══════════════════════════════════════════════════════════════════════════════
//  ConversationListViewModel（中栏--对话列表，仅消费信号）
// ═══════════════════════════════════════════════════════════════════════════════

/// <summary>中栏对话列表 ViewModel。仅消费 UiSignal，不读内核 ConversationModule。
/// 区分两条消息路径：agent 可见消息（经信号到达）+ UI 提示消息（AddNotice，agent 不感知）。</summary>
public sealed class ConversationListViewModel : ViewModelBase
{
    private AvaloniaBridgeModule? _bridge;
    private Guid _currentAgentId; // 由 AgentSelectedSignal 驱动
    private ChatItemViewModel? _streamingItem; // S2：流式占位条目（思考+正文合一）

    // 流式 UI 卡死修复：正文/思考各用 StringBuilder 累积，批次信号到达时一次性刷新
    // Text/ThinkingText（消除逐 chunk 追加的 O(n²) 拼接 + 降低 PropertyChanged 通知频率）。
    private readonly StringBuilder _textBuilder = new();
    private readonly StringBuilder _thinkingBuilder = new();

    public ObservableCollection<ChatItemViewModel> Items { get; } = new();

    /// <summary>Items 集合变化通知（供主 VM 订阅以重算发送按钮启用态）。</summary>
    public event Action? ItemsChanged;

    public ConversationListViewModel()
    {
        Items.CollectionChanged += (_, _) => ItemsChanged?.Invoke();
    }

    /// <summary>空输入续跑判定：末尾最后一个非 Notice/Error 条目是否为 User 或 ToolCall（忽略 UI 提示与错误）。</summary>
    public bool CanResume
    {
        get
        {
            var last = Items.LastOrDefault(i => i.Kind is not ChatKind.Notice and not ChatKind.Error);
            return last is not null && (last.Kind is ChatKind.User or ChatKind.ToolCall);
        }
    }

    public void Initialize(AvaloniaBridgeModule bridge)
    {
        _bridge = bridge;
        bridge.SignalEmitted += OnSignal;
    }

    public void Shutdown()
    {
        // CS0070：事件不可经 null 条件运算符访问——改为显式判空
        if (_bridge is not null)
            _bridge.SignalEmitted -= OnSignal;
        _streamingItem = null;
        _textBuilder.Clear();
        _thinkingBuilder.Clear();
        Items.Clear();
    }

    private void OnSignal(UiSignal signal)
    {
        switch (signal)
        {
            case AgentSelectedSignal sel:
                _currentAgentId = sel.AgentId;
                _streamingItem = null;
                _textBuilder.Clear();
                _thinkingBuilder.Clear();
                if (sel.AgentId == Guid.Empty || sel.IsArchived)
                    Items.Clear();
                break;

            case HistoryLoadedSignal history:
                LoadHistory(history.Entries);
                break;

            case UserInputSubmittedSignal input:
                if (input.AgentId == _currentAgentId)
                {
                    Items.Add(new ChatItemViewModel
                    {
                        Kind = ChatKind.User,
                        Text = input.Text,
                        Timestamp = DateTime.Now,
                        BuildId = null, // 实时输入条目无 BuildId（尚未构建 entry）
                    });
                }
                break;

            case ReplyUpdatedSignal reply:
                if (reply.AgentId == _currentAgentId)
                {
                    // S2：移除流式占位条目（若有），替换为最终回复
                    if (_streamingItem is not null)
                    {
                        Items.Remove(_streamingItem);
                        _streamingItem = null;
                    }
                    var content = reply.Content;
                    // S2 修复：有正文或有思考内容时都创建 Content 条目（思考附在 Content 条目上）
                    if (!string.IsNullOrEmpty(content.Content) || !string.IsNullOrEmpty(content.ThinkingContent))
                    {
                        var item = new ChatItemViewModel
                        {
                            Kind = ChatKind.Content,
                            Text = content.Content ?? string.Empty,
                            Timestamp = DateTime.Now,
                            BuildId = reply.BuildId,
                        };
                        // S2：从 ReplyContentDto.ThinkingContent 填充最终思考内容
                        if (!string.IsNullOrEmpty(content.ThinkingContent))
                        {
                            item.ThinkingText = content.ThinkingContent;
                            item.IsThinkingExpanded = false; // 最终回复折叠
                        }
                        Items.Add(item);
                    }
                    foreach (var tc in content.ToolCalls)
                    {
                        Items.Add(new ChatItemViewModel
                        {
                            Kind = ChatKind.ToolCall,
                            ToolName = tc.Name,
                            ToolArgs = tc.ArgsJson,
                            ToolResultJson = tc.ResultJson,
                            Timestamp = DateTime.Now,
                        });
                    }
                }
                break;

            case ToolAwaitSignal toolAwait:
                // 工具等待指示器：流式轮次以工具调用结束（工具执行阶段无 UI 事件）——在正文下方显示等待动画。
                // EnsureStreamingItem：选中已流式结束的 agent 时 _streamingItem 可能为 null（选中前 Done 已到）——自动创建空条目显示三点。
                if (toolAwait.AgentId == _currentAgentId)
                {
                    EnsureStreamingItem().IsAwaitingTool = true;
                }
                break;

            case StreamStartSignal:
                if (signal.AgentId == _currentAgentId)
                {
                    _textBuilder.Clear();
                    _thinkingBuilder.Clear();
                    // 防重复条目：ReplyUpdated(Normal) 可能优先于 StreamStart(Background) 被处理——
                    // 此时旧流式条目已移除但 _streamingItem 变量仍引用旧对象；若再创建新条目会叠加。
                    // 防御性移除残留旧条目（正常时序下 _streamingItem 为 null，此分支无副作用）。
                    var previousAwait = _streamingItem?.IsAwaitingTool ?? false;
                    if (_streamingItem is not null)
                        Items.Remove(_streamingItem);
                    _streamingItem = CreateStreamingItem(previousAwait);
                    Items.Add(_streamingItem);
                }
                break;

            case StreamChunkBatchSignal batch:
                // 流式 UI 卡死修复：批量信号（桥接层聚合后投递）——批次内 Thinking/Reset/Content 按序累积到 builder
                // EnsureStreamingItem：选中已流式中的 agent 时 _streamingItem 可能为 null（选中前 StreamStart 已被忽略）——
                // 自动创建流式条目，后续 chunk 正常追加（否则静默丢弃，对话不刷新，需手动切出切回）。
                if (batch.AgentId == _currentAgentId)
                {
                    EnsureStreamingItem();
                    foreach (var chunk in batch.Chunks)
                        AppendStreamChunk(chunk);
                    SyncStreamingText();
                }
                break;

            case StreamChunkSignal chunk:
                // 单发防御路径（聚合正常时不使用）：复用 builder 逻辑保证行为一致
                if (chunk.AgentId == _currentAgentId && _bridge is not null)
                {
                    EnsureStreamingItem();
                    AppendStreamChunk(chunk.Chunk);
                    SyncStreamingText();
                }
                break;

            case StreamEndSignal:
                // 流式结束：不清除 _streamingItem（由 ReplyUpdatedSignal 替换）
                break;

            case FlowIdleSignal idle:
                // 流程结束后刷新当前 agent 历史（填充 BuildId）+ Agent 信息（委托预览/模块等）
                if (_currentAgentId != Guid.Empty && idle.AgentId == _currentAgentId)
                    _bridge?.RefreshCurrentAgent(_currentAgentId);
                break;

            case FlowInterruptedSignal interrupted:
                // S11：仅当前选中 agent 的中断信号处理
                if (interrupted.AgentId == _currentAgentId)
                {
                    // 移除残留流式占位（防御：中断信号优先级高于流式批次时占位仍在 Items 中）
                    if (_streamingItem is not null)
                        Items.Remove(_streamingItem);
                    _streamingItem = null;
                    AddNotice("请求已中断");
                }
                break;

            case ErrorSignal error:
                if (error.AgentId == _currentAgentId)
                {
                    // 移除残留流式占位（防御：错误信号插队到流式批次前时占位仍在 Items 中）
                    if (_streamingItem is not null)
                        Items.Remove(_streamingItem);
                    _streamingItem = null;
                    Items.Add(new ChatItemViewModel
                    {
                        Kind = ChatKind.Error,
                        Text = error.Message,
                        Timestamp = DateTime.Now,
                    });
                }
                break;
        }
    }

    /// <summary>
    /// 流式 UI 卡死修复：将单个 chunk 累积到 builder（Thinking 追加思考、Reset 清空两段、default 追加正文）。
    /// 不直接写 _streamingItem，由 <see cref="SyncStreamingText"/> 在批次结束时一次性刷新。
    /// </summary>
    private void AppendStreamChunk(UiStreamChunk chunk)
    {
        switch (chunk.Type)
        {
            case UiStreamChunkType.Thinking:
                // S2：思考 chunk 追加到思考 builder（不再创建独立条目）
                _thinkingBuilder.Append(chunk.Content);
                break;

            case UiStreamChunkType.Reset:
                // 网络波动重试：清空已显示内容，重试内容从头渲染
                _textBuilder.Clear();
                _thinkingBuilder.Clear();
                break;

            default:
                // 工具等待指示器：正文重新流动 = 工具执行已完成、agent 正在输出内容——清除等待动画。
                // 仅处理文本增量（Thinking 不触发清除：思考→工具调用轮次无正文，标志保持）。
                _textBuilder.Append(chunk.Content);
                if (_streamingItem is not null)
                    _streamingItem.IsAwaitingTool = false;
                break;
        }
    }

    /// <summary>流式 UI 卡死修复：将 builder 累积结果一次性写回流式条目（触发一次 PropertyChanged 通知）。</summary>
    private void SyncStreamingText()
    {
        if (_streamingItem is null) return;
        _streamingItem.ThinkingText = _thinkingBuilder.ToString();
        _streamingItem.Text = _textBuilder.ToString();
    }

    /// <summary>创建流式占位条目（S2：思考+正文合一，IsStreaming 节流渲染）。previousAwait 继承上轮工具等待标志。</summary>
    private ChatItemViewModel CreateStreamingItem(bool previousAwait)
    {
        return new ChatItemViewModel
        {
            Kind = ChatKind.Content,
            Text = string.Empty,
            Timestamp = DateTime.Now,
            IsThinkingExpanded = true, // S2：流式时思考展开
            IsStreaming = true, // markdown-render：流式占位条目走节流渲染
            // 工具等待指示器：继承上一轮标志（防多工具轮次间闪烁）。
            // 若上轮是工具轮次、本轮仍为工具轮次，标志保持到 Done 再次触发（无变化不闪烁）；
            // 若本轮为纯文本轮次，正文 Text chunk 出现即清除（AppendStreamChunk default 分支）。
            IsAwaitingTool = previousAwait,
        };
    }

    /// <summary>确保存在流式占位条目；若为 null 自动创建。
    /// 覆盖"选中已流式中的 agent"场景：StreamStart 信号早于选中到达被忽略 → _streamingItem 为 null →
    /// 流式 chunk 若不自动创建条目会被静默丢弃（对话不刷新，需手动切出切回）。</summary>
    private ChatItemViewModel EnsureStreamingItem()
    {
        if (_streamingItem is null)
        {
            _streamingItem = CreateStreamingItem(false);
            Items.Add(_streamingItem);
        }
        return _streamingItem;
    }

    /// <summary>从 HistoryLoadedSignal 加载历史（Notice 条目不保留，避免位置漂移；Error 条目不保留原位置，追加到末尾保持可见）。</summary>
    private void LoadHistory(IReadOnlyList<HistoryEntryDto> entries)
    {
        _streamingItem = null;
        // 修复：保留已有错误条目——内核历史不含错误（ConversationModule 不记录错误），
        // FlowIdleSignal 后 RefreshCurrentAgent -> LoadHistory 会 Clear 重建，
        // 若不保留，ErrorSignal 刚添加的错误条目会被立即清掉（报错信息不弹）。
        var errorItems = Items.Where(i => i.Kind == ChatKind.Error).ToList();
        Items.Clear();

        foreach (var entry in entries)
        {
            switch (entry)
            {
                case UserInputEntryDto userInput:
                    Items.Add(new ChatItemViewModel
                    {
                        Kind = ChatKind.User,
                        Text = userInput.Text,
                        Timestamp = userInput.Timestamp,
                        BuildId = userInput.BuildId,
                    });
                    break;

                case ReplyEntryDto reply:
                    // S2 修复：有正文或有思考内容时都创建 Content 条目
                    if (!string.IsNullOrEmpty(reply.Reply.Content) || !string.IsNullOrEmpty(reply.Reply.ThinkingContent))
                    {
                        var item = new ChatItemViewModel
                        {
                            Kind = ChatKind.Content,
                            Text = reply.Reply.Content ?? string.Empty,
                            Timestamp = reply.Timestamp,
                            BuildId = reply.BuildId,
                        };
                        // S2：历史加载时填充 ThinkingText，折叠
                        if (!string.IsNullOrEmpty(reply.Reply.ThinkingContent))
                        {
                            item.ThinkingText = reply.Reply.ThinkingContent;
                            item.IsThinkingExpanded = false;
                        }
                        Items.Add(item);
                    }
                    foreach (var tc in reply.Reply.ToolCalls)
                    {
                        Items.Add(new ChatItemViewModel
                        {
                            Kind = ChatKind.ToolCall,
                            ToolName = tc.Name,
                            ToolArgs = tc.ArgsJson,
                            ToolResultJson = tc.ResultJson,
                            Timestamp = tc.Timestamp,
                        });
                    }
                    break;
            }
        }

        // 错误条目追加到历史末尾（保持可见，直到切换 agent 清空会话）
        foreach (var errorItem in errorItems)
            Items.Add(errorItem);
    }

    /// <summary>添加 UI 提示消息（只面向用户，不进 agent 对话历史）。</summary>
    public void AddNotice(string text)
    {
        Items.Add(new ChatItemViewModel { Kind = ChatKind.Notice, Text = text, Timestamp = DateTime.Now });
    }
}

public enum ChatKind { User, Thinking, Content, ToolCall, ToolResult, Error, Notice }

/// <summary>对话条目 VM。Text 属性经 SetProperty 通知（支持流式增量更新）。</summary>
public sealed class ChatItemViewModel : ViewModelBase
{
    public ChatKind Kind { get; set; }

    private string _text = string.Empty;
    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value))
                ScheduleRender();
        }
    }

    public string ToolName { get; set; } = string.Empty;
    public string ToolArgs { get; set; } = string.Empty;
    public string? ToolResultJson { get; set; }
    public DateTime Timestamp { get; set; }

    /// <summary>条目构建标识（ADR 0033 S7）。User/Content 类型条目填充，ToolCall/Notice/Error 为 null。</summary>
    public string? BuildId { get; set; }

    /// <summary>S2：思考内容（Content 条目的附件属性，不再创建独立条目）。</summary>
    private string? _thinkingText;
    public string? ThinkingText
    {
        get => _thinkingText;
        set
        {
            if (SetProperty(ref _thinkingText, value))
            {
                RaisePropertyChanged(nameof(HasThinking));
                ScheduleRender();
            }
        }
    }

    /// <summary>S2：是否有思考内容（为空时隐藏思考区域）。</summary>
    public bool HasThinking => !string.IsNullOrEmpty(ThinkingText);

    /// <summary>
    /// 工具等待指示器：流式轮次以工具调用结束（进入工具执行阶段）时置 true，
    /// 在已接受完毕的正文下方显示等待动画（三点渐变）。正文重新流动（Text chunk）或条目被替换/移除时清除。
    /// </summary>
    private bool _isAwaitingTool;
    public bool IsAwaitingTool
    {
        get => _isAwaitingTool;
        set => SetProperty(ref _isAwaitingTool, value);
    }

    /// <summary>S2：思考区域展开/折叠状态（流式时 true，历史加载时 false）。</summary>
    private bool _isThinkingExpanded;
    public bool IsThinkingExpanded
    {
        get => _isThinkingExpanded;
        set
        {
            if (SetProperty(ref _isThinkingExpanded, value))
            {
                RaisePropertyChanged(nameof(ThinkingArrow));
                RebuildThinkingControl();
            }
        }
    }

    /// <summary>markdown-render：是否为流式占位条目（流式渲染走节流窗口；最终条目立即全量渲染）。</summary>
    internal bool IsStreaming { get; set; }

    /// <summary>markdown-render：正文 Markdown 渲染产物控件。</summary>
    private Control? _renderedContent;
    public Control? RenderedContent
    {
        get => _renderedContent;
        private set => SetProperty(ref _renderedContent, value);
    }

    /// <summary>markdown-render：思考内容 Markdown 渲染产物控件（折叠时为 null）。</summary>
    private Control? _renderedThinking;
    public Control? RenderedThinking
    {
        get => _renderedThinking;
        private set => SetProperty(ref _renderedThinking, value);
    }

    /// <summary>markdown-render：流式渲染节流计时器（约 200ms 窗口，窗口内最后一次文本生效）。</summary>
    private DispatcherTimer? _renderTimer;

    /// <summary>markdown-render：安排渲染——非流式条目立即渲染；流式条目走节流窗口。</summary>
    private void ScheduleRender()
    {
        if (!IsStreaming)
        {
            RebuildRenderedControls();
            return;
        }
        _renderTimer ??= CreateRenderTimer();
        _renderTimer.Start();
    }

    private DispatcherTimer CreateRenderTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            RebuildRenderedControls();
        };
        return timer;
    }

    /// <summary>markdown-render：重建正文 + 思考渲染控件。仅 Content（助手回复）渲染 markdown；
    /// User/Notice/Error 等条目保持纯文本（避免 List&lt;class&gt; 等尖括号被当作 HTML 吞掉）。</summary>
    private void RebuildRenderedControls()
    {
        RenderedContent = IsContent ? MarkdownRenderer.Render(Text) : null;
        RebuildThinkingControl();
    }

    /// <summary>markdown-render：重建思考渲染控件（仅展开且含思考内容时构建；compact=暗色小一号与正文区分）。</summary>
    private void RebuildThinkingControl()
        => RenderedThinking = HasThinking && IsThinkingExpanded
            ? MarkdownRenderer.Render(ThinkingText, compact: true)
            : null;

    /// <summary>S2：箭头字符（展开 ▼ / 折叠 ▶）。</summary>
    public string ThinkingArrow => IsThinkingExpanded ? "▼" : "▶";

    /// <summary>是否有工具调用（供 axaml IsVisible 绑定）。</summary>
    public bool HasToolCall => !string.IsNullOrEmpty(ToolName);

    /// <summary>工具显示名（供 axaml 绑定）。</summary>
    public string ToolDisplay => string.IsNullOrEmpty(ToolName) ? "" : $"工具: {ToolName}";

    /// <summary>工具调用参数/结果展开状态（默认折叠，仅显示 tool 名）。</summary>
    private bool _isToolExpanded;
    public bool IsToolExpanded
    {
        get => _isToolExpanded;
        set
        {
            if (SetProperty(ref _isToolExpanded, value))
                RaisePropertyChanged(nameof(ToolArrow));
        }
    }

    /// <summary>工具折叠箭头（展开 ▼ / 折叠 ▶）。</summary>
    public string ToolArrow => IsToolExpanded ? "▼" : "▶";

    /// <summary>类型中文名（供 Inspector 展示）。</summary>
    public string KindDisplay => Kind switch
    {
        ChatKind.User => "用户输入",
        ChatKind.Thinking => "思考",
        ChatKind.Content => "回复正文",
        ChatKind.ToolCall => "工具调用",
        ChatKind.ToolResult => "工具结果",
        ChatKind.Error => "错误",
        ChatKind.Notice => "提示",
        _ => Kind.ToString(),
    };

    /// <summary>是否为用户输入（供 axaml 色条样式绑定）。</summary>
    public bool IsUser => Kind == ChatKind.User;

    /// <summary>是否为回复正文（供 axaml 色条样式绑定）。</summary>
    public bool IsContent => Kind == ChatKind.Content;

    /// <summary>是否为工具调用（供 axaml 色条样式绑定）。</summary>
    public bool IsToolCall => Kind == ChatKind.ToolCall;

    /// <summary>是否为错误（供 axaml 色条样式绑定）。</summary>
    public bool IsError => Kind == ChatKind.Error;

    /// <summary>S2：是否为思考内容（兼容旧独立思考条目 + 新附件属性）。</summary>
    public bool IsThinking => Kind == ChatKind.Thinking || HasThinking;

    /// <summary>简化角色标签（供中栏卡片标签行绑定）。</summary>
    public string RoleLabel => Kind switch
    {
        ChatKind.User => "用户",
        ChatKind.Thinking => "思考",
        ChatKind.Content => "助手",
        ChatKind.ToolCall => "工具",
        ChatKind.ToolResult => "工具",
        ChatKind.Error => "错误",
        ChatKind.Notice => "提示",
        _ => Kind.ToString(),
    };

    /// <summary>是否为 UI 提示消息（供 axaml 斜体暗色样式绑定）。</summary>
    public bool IsNotice => Kind == ChatKind.Notice;

    /// <summary>R3：是否显示底部操作按钮栏（User/Content/ToolCall 条目）。</summary>
    public bool CanShowActions => IsUser || IsContent || IsToolCall;

    /// <summary>R3：复制文本——正文 + 思考过程 + 工具调用明细，仅存在时输出对应段。</summary>
    public string CopyText
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(Text))
                parts.Add(Text);
            if (HasThinking)
                parts.Add($"【思考过程】\n{ThinkingText}");
            if (HasToolCall)
            {
                var tool = $"【工具调用: {ToolName}】\n参数: {ToolArgs}";
                if (!string.IsNullOrEmpty(ToolResultJson))
                    tool += $"\n结果: {ToolResultJson}";
                parts.Add(tool);
            }
            return string.Join("\n\n", parts);
        }
    }
}

// ═══════════════════════════════════════════════════════════════════════════════
//  InspectorViewModel（右栏--信息面板 + 编辑器，ADR 0033 S9）
// ═══════════════════════════════════════════════════════════════════════════════

/// <summary>Inspector 模式：监视器（只读信息）/ 编辑器（可编辑表单）。</summary>
public enum InspectorMode { Monitor, Editor }

/// <summary>右栏 Inspector ViewModel。监视器模式消费信号显示信息；编辑器模式显示编辑表单（ADR 0033 S9）。</summary>
public sealed class InspectorViewModel : ViewModelBase
{
    private AvaloniaBridgeModule? _bridge;
    private InspectorMode _mode = InspectorMode.Monitor;
    private string? _editorError;
    private Control? _editorPanel;
    private EditHandle? _currentHandle;
    private ChatItemViewModel? _currentChatItem;
    private readonly EditStrategyRegistry _strategyRegistry = new();
    private Guid _selectedAgentId;

    /// <summary>构造函数--注册定制编辑策略。</summary>
    public InspectorViewModel()
    {
        _strategyRegistry.Register("KBConnectorModule", new KbEditStrategy());
    }

    /// <summary>当前模式（默认 Monitor）。</summary>
    public InspectorMode Mode
    {
        get => _mode;
        private set
        {
            if (SetProperty(ref _mode, value))
            {
                RaisePropertyChanged(nameof(IsMonitor));
                RaisePropertyChanged(nameof(IsEditor));
            }
        }
    }

    /// <summary>是否为监视器模式（供 axaml 绑定）。</summary>
    public bool IsMonitor => Mode == InspectorMode.Monitor;

    /// <summary>是否为编辑器模式（供 axaml 绑定）。</summary>
    public bool IsEditor => Mode == InspectorMode.Editor;

    /// <summary>编辑器错误文本（校验失败时显示）。</summary>
    public string? EditorError
    {
        get => _editorError;
        private set => SetProperty(ref _editorError, value);
    }

    /// <summary>编辑器面板控件（由编辑策略生成）。</summary>
    public Control? EditorPanel
    {
        get => _editorPanel;
        private set => SetProperty(ref _editorPanel, value);
    }

    /// <summary>当前选中 agent 的可编辑模块列表（供监视器模块列表 section 绑定）。</summary>
    public ObservableCollection<EditableModuleDto> EditableModules { get; } = new();

    /// <summary>当前选中 agent 的可删除模块列表（供监视器可删除模块列表 section 绑定）。</summary>
    public ObservableCollection<DeletableModuleDto> DeletableModules { get; } = new();

    /// <summary>当前监视器展示的消息条目是否可编辑（仅 Content 类型有 BuildId 时为 true）。供"编辑"按钮可见性绑定。</summary>
    public bool CanEditCurrentItem => _currentChatItem?.BuildId is not null;

    /// <summary>当前监视器是否展示 agent 视图（非消息视图）。供隐藏"可编辑模块"等 agent 特有区块。</summary>
    public bool IsAgentView => _isAgentView;
    private bool _isAgentView;

    /// <summary>是否可保存当前 agent（仅主 agent + 空闲态 + 非归档时可保存）。</summary>
    public bool CanSaveAgent
    {
        get => _canSaveAgent;
        private set => SetProperty(ref _canSaveAgent, value);
    }
    private bool _canSaveAgent;

    /// <summary>是否可激活当前归档（S6/R6：仅归档主 agent 可激活）。</summary>
    public bool CanActivateArchive
    {
        get => _canActivateArchive;
        private set => SetProperty(ref _canActivateArchive, value);
    }
    private bool _canActivateArchive;

    private string _message = "选中条目后显示详情";
    public string Message
    {
        get => _message;
        set => SetProperty(ref _message, value);
    }

    /// <summary>信息条目列表（键值对，只读展示）。</summary>
    public ObservableCollection<InspectorItem> Items { get; } = new();

    /// <summary>分组标题（如"基本信息"/"作为父发起的委托"等），供 UI 分段展示。</summary>
    public ObservableCollection<InspectorSection> Sections { get; } = new();

    /// <summary>是否显示条目列表（无选中时为 false）。</summary>
    public bool HasContent => Sections.Count > 0;

    public void Initialize(AvaloniaBridgeModule bridge)
    {
        _bridge = bridge;
        bridge.SignalEmitted += OnSignal;
    }

    public void Shutdown()
    {
        // CS0070：事件不可经 null 条件运算符访问——改为显式判空
        if (_bridge is not null)
            _bridge.SignalEmitted -= OnSignal;
    }

    // ═══════════════════════════════════════════════════════════
    //  模式切换
    // ═══════════════════════════════════════════════════════════

    /// <summary>取消编辑并切回监视器模式（句柄失效，严格单选取消语义）。</summary>
    public void SwitchToMonitor()
    {
        _currentHandle?.Invalidate();
        _currentHandle = null;
        Mode = InspectorMode.Monitor;
        EditorPanel = null;
        EditorError = null;
    }

    /// <summary>切到编辑器模式（需已有有效句柄）。</summary>
    private void SwitchToEditor()
    {
        if (_currentHandle is null) return;
        Mode = InspectorMode.Editor;
    }

    // ═══════════════════════════════════════════════════════════
    //  编辑入口（由主 VM 调用）
    // ═══════════════════════════════════════════════════════════

    /// <summary>开始模块编辑（由主 VM SelectModule 调用）。</summary>
    public void BeginModuleEdit(AvaloniaBridgeModule bridge, Guid agentId, EditableModuleDto module, bool isBusy)
    {
        if (isBusy)
        {
            EditorError = "请求进行中，不可编辑";
            SwitchToEditor();
            return;
        }

        var handle = bridge.BeginModuleEdit(agentId, module.ModuleTypeId);
        if (handle is null)
        {
            EditorError = "无法编辑此模块";
            SwitchToEditor();
            return;
        }

        StartEdit(bridge, handle);
    }

    /// <summary>开始条目编辑（由主 VM SelectChatItem 调用）。</summary>
    public void BeginEntryEdit(AvaloniaBridgeModule bridge, Guid agentId, string buildId, bool isBusy)
    {
        if (isBusy)
        {
            EditorError = "请求进行中，不可编辑";
            SwitchToEditor();
            return;
        }

        var handle = bridge.BeginEntryEdit(agentId, buildId);
        if (handle is null)
        {
            EditorError = "此条目不可编辑";
            SwitchToEditor();
            return;
        }

        StartEdit(bridge, handle);
    }

    /// <summary>通用编辑启动流程：取快照 -> 解析策略 -> 生成面板 -> 切编辑器。</summary>
    private void StartEdit(AvaloniaBridgeModule bridge, EditHandle handle)
    {
        _currentHandle = handle;
        var snapshot = bridge.GetSnapshot(handle);
        if (snapshot is null)
        {
            EditorError = "无法获取编辑快照";
            SwitchToEditor();
            return;
        }

        var typeName = snapshot.TryGetPropertyValue("__type", out var tn) ? tn?.GetValue<string>() : null;
        var strategy = _strategyRegistry.Resolve(typeName);
        EditorError = null;
        EditorPanel = strategy.CreateEditPanel(snapshot, ApplyCallback);
        SwitchToEditor();
    }

    /// <summary>保存/取消回调（由编辑面板按钮调用）。modifiedJson 为 null 表示取消。</summary>
    private void ApplyCallback(JsonObject? modifiedJson)
    {
        if (_bridge is null || _currentHandle is null) return;

        // null = 取消
        if (modifiedJson is null)
        {
            CancelEdit();
            return;
        }

        var result = _bridge.ApplyEdit(_currentHandle, modifiedJson);
        if (result.Success)
        {
            EditorError = null;
            var agentId = _currentHandle.AgentId;
            SwitchToMonitor();
            // IQ7：触发刷新信号
            _bridge.RefreshAfterEdit(agentId);
        }
        else
        {
            // 校验失败：留编辑器显示错误
            EditorError = result.Error;
        }
    }

    /// <summary>取消编辑（切回监视器，丢弃修改）。</summary>
    public void CancelEdit()
    {
        EditorError = null;
        SwitchToMonitor();
    }

    /// <summary>显示删除失败错误（在监视器模式提示，不进入编辑器）。</summary>
    public void ShowDeleteError(string? error)
    {
        if (string.IsNullOrEmpty(error)) return;
        Message = $"删除失败：{error}";
    }

    // ═══════════════════════════════════════════════════════════
    //  信号处理
    // ═══════════════════════════════════════════════════════════

    private void OnSignal(UiSignal signal)
    {
        switch (signal)
        {
            case AgentSelectedSignal sel:
                if (sel.AgentId == Guid.Empty)
                {
                    // 空选：显空态
                    Sections.Clear();
                    EditableModules.Clear();
                    DeletableModules.Clear();
                    Message = "选中条目后显示详情";
                    RaisePropertyChanged(nameof(HasContent));
                }
                // 活跃/归档节点：等 AgentInfoSignal 到达后显示
                break;

            case AgentInfoSignal info:
                if (Guid.TryParse(info.Info.Id, out var parsedId))
                    _selectedAgentId = parsedId;
                ShowAgentInfo(info.Info);
                break;

            case ChatItemSelectedSignal item:
                ShowChatItemInfo(item.Item);
                break;

            case AgentTreeChangedSignal:
                // agent 变为活跃态时取消编辑（运行中不可编辑）；暂停态 = 编辑安全窗口，不打断编辑（R1）
                if (_selectedAgentId != Guid.Empty)
                {
                    var state = _bridge?.GetDisplayState(_selectedAgentId);
                    if ((state is AgentNodeState.Active or AgentNodeState.WaitingHandles) && !(_bridge?.IsAgentPaused(_selectedAgentId) ?? false))
                        SwitchToMonitor();
                }
                break;
        }
    }

    /// <summary>从 AgentInfoDto 构建 InspectorSection 列表 + 可编辑模块列表。</summary>
    private void ShowAgentInfo(AgentInfoDto info)
    {
        // 严格单选取消：进入 agent 视图即取消任何进行中的编辑
        SwitchToMonitor();
        _currentChatItem = null;
        _isAgentView = true;

        // 仅空闲态主 agent 可保存；仅归档主 agent 可激活
        CanSaveAgent = !info.IsArchived && info.State == AgentNodeState.Idle && info.Delegation is null;
        CanActivateArchive = info.IsArchived;

        Sections.Clear();
        Message = string.Empty;

        // === 基本信息 ===
        var basic = new InspectorSection(info.IsArchived ? "归档 Agent 信息" : "基本信息");
        basic.Items.Add(new InspectorItem("Id", info.Id));
        basic.Items.Add(new InspectorItem("Role", info.Role));
        if (!info.IsArchived)
            basic.Items.Add(new InspectorItem("模块数", info.ModuleCount.ToString()));

        if (info.IsArchived)
        {
            basic.Items.Add(new InspectorItem("归档 Id", info.ArchiveId ?? "(无)"));
            basic.Items.Add(new InspectorItem("状态", "已归档（agent 已销毁）"));
            if (!string.IsNullOrEmpty(info.DelegationTypeId))
                basic.Items.Add(new InspectorItem("委托类型", info.DelegationTypeId));
            basic.Items.Add(new InspectorItem("汇报状态",
                info.HasReport ? $"已汇报 ({info.ReportTypeId ?? "未知"})" : "未汇报"));
        }
        else if (info.Delegation is not null)
        {
            basic.Items.Add(new InspectorItem("父 Agent", info.Delegation.ParentAgentIdShort));
            basic.Items.Add(new InspectorItem("被委托类型", info.Delegation.DelegationTypeId));
        }
        else
        {
            basic.Items.Add(new InspectorItem("身份", "主 Agent（无委托）"));
        }
        Sections.Add(basic);

        // === 作为父发起的委托 ===
        if (info.SubDelegations.Count > 0)
        {
            var parentSection = new InspectorSection($"作为父发起的委托（{info.SubDelegations.Count}）");
            foreach (var sub in info.SubDelegations)
            {
                parentSection.Items.Add(new InspectorItem(
                    $"委托 {sub.DelegationIdShort}", $"类型: {sub.DelegationTypeId}"));
                parentSection.Items.Add(new InspectorItem("  子 Agent", sub.ChildAgentIdShort));
                parentSection.Items.Add(new InspectorItem("  汇报状态",
                    sub.HasReport ? $"已汇报 ({sub.ReportTypeId})" : "进行中"));
                if (!string.IsNullOrEmpty(sub.ChildArchiveId))
                    parentSection.Items.Add(new InspectorItem("  归档 Id", sub.ChildArchiveId));
            }
            Sections.Add(parentSection);
        }

        // === 被委托详情 ===
        if (info.Delegation is not null)
        {
            var childSection = new InspectorSection("被委托详情");
            childSection.Items.Add(new InspectorItem("委托内容", info.Delegation.FormattedDelegationPreview));
            Sections.Add(childSection);
        }

        // === 可编辑模块列表 ===
        EditableModules.Clear();
        foreach (var m in info.EditableModules)
            EditableModules.Add(m);

        // === 可删除模块列表 ===
        DeletableModules.Clear();
        foreach (var m in info.DeletableModules)
            DeletableModules.Add(m);

        RaisePropertyChanged(nameof(HasContent));
        RaisePropertyChanged(nameof(CanEditCurrentItem));
        RaisePropertyChanged(nameof(IsAgentView));
    }

    /// <summary>从 ChatItemViewModel 构建条目信息 section。</summary>
    private void ShowChatItemInfo(ChatItemViewModel item)
    {
        // 严格单选取消：进入新消息视图即取消任何进行中的编辑
        SwitchToMonitor();
        _currentChatItem = item;
        _isAgentView = false;

        // 消息视图无 agent 操作按钮
        CanSaveAgent = false;
        CanActivateArchive = false;

        // 清空残留模块列表（消息侧无模块）
        EditableModules.Clear();
        DeletableModules.Clear();

        Sections.Clear();
        Message = string.Empty;

        var basic = new InspectorSection("条目信息");
        basic.Items.Add(new InspectorItem("类型", item.KindDisplay));
        basic.Items.Add(new InspectorItem("时间", item.Timestamp.ToString("HH:mm:ss")));
        Sections.Add(basic);

        // 正文内容
        if (!string.IsNullOrEmpty(item.Text))
        {
            var contentSection = new InspectorSection("内容");
            contentSection.Items.Add(new InspectorItem("正文", item.Text));
            Sections.Add(contentSection);
        }

        // 工具调用详情
        if (item.HasToolCall)
        {
            var toolSection = new InspectorSection("工具调用");
            toolSection.Items.Add(new InspectorItem("工具名", item.ToolName));
            toolSection.Items.Add(new InspectorItem("参数", item.ToolArgs));
            toolSection.Items.Add(new InspectorItem("结果", item.ToolResultJson ?? "(无)"));
            Sections.Add(toolSection);
        }

        RaisePropertyChanged(nameof(HasContent));
        RaisePropertyChanged(nameof(CanEditCurrentItem));
        RaisePropertyChanged(nameof(IsAgentView));
    }
}

/// <summary>Inspector 信息条目（键值对）。</summary>
public sealed class InspectorItem
{
    public string Key { get; }
    public string Value { get; }
    public InspectorItem(string key, string value) { Key = key; Value = value; }
}

/// <summary>Inspector 分组。</summary>
public sealed class InspectorSection
{
    public string Title { get; }
    public ObservableCollection<InspectorItem> Items { get; } = new();
    public InspectorSection(string title) { Title = title; }
}

/// <summary>
/// 反思目标——"优化"→"反思..."第一步解析结果：
/// IsMainAgent=true 表示选中当前主 agent（保存归档延迟到反馈确认后 StartReflection）；
/// 否则 ArchiveId 为待反思的归档 ID。
/// </summary>
public sealed record ReflectionTarget(bool IsMainAgent, string? ArchiveId);
