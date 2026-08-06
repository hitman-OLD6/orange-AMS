using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json.Nodes;

using Avalonia.Controls;
using Avalonia.Platform.Storage;

using Orange.Ams;
using Orange.Ams.App;
using Orange.Ams.Assets;
using Orange.Ams.UI.Bridges;
using Orange.Ams.UI.Editing;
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
    private MainViewMode _viewMode = MainViewMode.Home;
    private Guid _currentAgentId;
    private string? _currentArchiveId; // S6：当前选中归档节点的 archiveId（激活用）
    private bool _currentIsArchived; // S6：当前选中是否为归档节点
    private ArchiveViewerViewModel? _archiveViewer; // S7：当前归档查看器 VM（单开模式）
    private Window? _archiveViewerWindow; // 归档查看器窗口引用（激活时需关闭）
    private FollowModeController? _followMode; // 跟随模式控制器（对话视图生命周期）
    private bool _isFollowModeEnabled; // 跟随模式开关（内存态，初始来自配置）

    /// <summary>主窗口视图模式（三态）。</summary>
    public MainViewMode ViewMode
    {
        get => _viewMode;
        private set
        {
            if (SetProperty(ref _viewMode, value))
            {
                RaisePropertyChanged(nameof(IsHomeView));
                RaisePropertyChanged(nameof(IsNewAgentMenuView));
                RaisePropertyChanged(nameof(IsConversationView));
                // 离开主界面时清空状态消息
                if (value != MainViewMode.Home)
                    HomeStatusMessage = null;
            }
        }
    }

    /// <summary>是否为主界面（归档列表 + 新建按钮）。</summary>
    public bool IsHomeView => ViewMode == MainViewMode.Home;

    /// <summary>是否为新建 Agent 菜单。</summary>
    public bool IsNewAgentMenuView => ViewMode == MainViewMode.NewAgentMenu;

    /// <summary>是否为对话视图。</summary>
    public bool IsConversationView => ViewMode == MainViewMode.Conversation;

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
    public ConversationListViewModel Conversation { get; } = new();
    public InspectorViewModel Inspector { get; } = new();

    public string InputText
    {
        get => _inputText;
        set => SetProperty(ref _inputText, value);
    }

    /// <summary>S8：当前选中 agent 是否繁忙（运行中）。由 AgentSelectedSignal 设置，FlowIdleSignal/FlowInterruptedSignal 清除。</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    /// <summary>S8：按钮固定显示"发送"（中断移到左栏）。</summary>
    public string SubmitButtonText => "发送";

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
            _currentAgentId = Guid.Empty;
            _currentArchiveId = null;
            _currentIsArchived = false;
            IsBusy = false;
            _bridge?.SelectAgent(null, false, null);
        }
        else
        {
            _currentAgentId = node.AgentId;
            _currentArchiveId = node.ArchiveId;
            _currentIsArchived = node.IsArchived;
            // S8：选中 agent 时查询状态设置 IsBusy
            IsBusy = !node.IsArchived && node.State == AgentNodeState.Active;
            _bridge?.SelectAgent(node.AgentId, node.IsArchived, node.ArchiveId);
        }
    }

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

    /// <summary>激活当前选中的归档主 agent（R6）。由 Inspector"激活"按钮调用。</summary>
    public void ActivateSelectedArchive()
    {
        if (_app is null || _currentArchiveId is null) return;
        // M-12：激活后必须重新取新桥接 + 重新订阅 + 刷新树 + 切视图（复用 ActivateArchive 收尾），
        // 否则信号全部丢失，激活归档后 UI 完全不刷新。
        try
        {
            // S8/Q12：激活编排归 OrangeApp，VM 传入 bridgeFactory 复用当前桥接工厂模式
            _app.ActivateMainAgentArchive(_currentArchiveId, CreateAvaloniaBridge, _cts.Token);
        }
        catch (Exception)
        {
            return;
        }

        // 初始化 VM 订阅 + 刷新树 + 切换视图（ActivateMainAgentArchive 已完成 Shutdown + LoadMainAgent + Bridge.Start）
        _bridge = (AvaloniaBridgeModule)_app.Bridge!;
        AttachToBridge();
        _bridge.RefreshTree();
        // F-修复：激活归档后自动选中主 agent 节点——SelectAgent 触发 HistoryLoadedSignal/AgentInfoSignal，
        // 否则对话历史不加载（需发消息/手动刷新才显示）
        if (_app.MainAgent is { IsDestroyed: false } main)
            _bridge.SelectAgent(main.Id, false, null);
        ViewMode = MainViewMode.Conversation;
    }

    /// <summary>创建 Avalonia 桥接的工厂方法（供 ActivateMainAgentArchive 注入）。</summary>
    private static Orange.Ams.Bridges.BridgeModuleBase CreateAvaloniaBridge(Agent agent)
    {
        return new AvaloniaBridgeModule();
    }

    /// <summary>选中对话条目：转发到桥接 SelectChatItem 门户，不再自动进入编辑器。需通过"编辑"按钮手动触发。</summary>
    public void SelectChatItem(ChatItemViewModel item)
    {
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

    /// <summary>当前选中的模块 DTO（S10 单选模型状态）。</summary>
    private EditableModuleDto? _selectedModule;

    /// <summary>主 VM 信号分发：仅处理流程级信号。</summary>
    private void OnSignal(UiSignal signal)
    {
        switch (signal)
        {
            case FlowIdleSignal idle:
                // FQ5：仅当前选中 agent 的 Idle 信号清除 IsBusy
                if (idle.AgentId == _currentAgentId)
                    IsBusy = false;
                break;
            case FlowInterruptedSignal interrupted:
                // S8+FQ5：仅当前选中 agent 的中断信号处理
                if (interrupted.AgentId == _currentAgentId)
                {
                    IsBusy = false;
                    InputText = string.Empty; // S8：中断后清空输入框
                }
                break;
        }
    }

    /// <summary>S8：中断指定 agent（由左栏中断按钮调用）。</summary>
    public void InterruptAgent(Guid agentId)
    {
        _bridge?.Interrupt(agentId);
    }

    /// <summary>S8：提交消息（fire-and-forget）。中栏按钮纯发送，中断移到左栏。</summary>
    public Task SubmitAsync(string text)
    {
        if (_bridge is null || string.IsNullOrWhiteSpace(text)) return Task.CompletedTask;

        InputText = string.Empty;
        IsBusy = true;
        _bridge.Submit(text); // fire-and-forget
        return Task.CompletedTask;
    }

    /// <summary>初始化：存 app 引用 + 加载归档列表 + 订阅资产重载。不创建 agent、不启动桥接。</summary>
    public void Initialize(OrangeApp app)
    {
        _app = app;
        IsFollowModeEnabled = app.Config.EnableFollowMode; // 跟随模式默认来自配置（首次进入对话视图前确定）
        RefreshArchiveList();
        RefreshEntryRoles();
        _app.Assets.AssetsReloaded += OnAssetsReloaded;
    }

    /// <summary>资产重载完成：刷新入口 Role 列表 + 归档列表。</summary>
    private void OnAssetsReloaded()
    {
        RefreshEntryRoles();
        RefreshArchiveList();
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
            if (ViewMode == MainViewMode.Conversation)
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

    /// <summary>版本切换成功回调：提示 + 回主界面重建 agent（P5-UI-5 Q2 裁决）。</summary>
    private void OnVersionSwitched(string versionId)
    {
        HomeStatusMessage = $"版本已切换为 {versionId}，请重新创建 Agent 开始工作。";
        ReturnToHome();
    }

    /// <summary>
    /// 解析反思目标（顶部"优化"→"反思..."第一步，仅对话视图可用）：
    /// - 选中归档节点（有 ArchiveId）→ 返回该归档（IsMainAgent=false）
    /// - 选中当前主 agent（活跃/空闲）→ 返回主 agent 标记（IsMainAgent=true；保存归档延迟到确认后 StartReflection）
    /// - 选中其他活跃节点（子 agent）→ 提示（子 agent 归档仅经委托树，无独立反思入口）
    /// - 未选中 → 提示
    /// 返回 null 表示无有效目标（原因已提示）。
    /// </summary>
    public ReflectionTarget? ResolveReflectionTarget()
    {
        if (_app is null) return null;

        // 1) 选中归档节点 → 反思该归档
        if (!string.IsNullOrEmpty(_currentArchiveId))
            return new ReflectionTarget(IsMainAgent: false, ArchiveId: _currentArchiveId);

        // 2) 选中当前主 agent（活跃/空闲）→ 确认后保存归档再反思
        if (_currentAgentId != Guid.Empty && _currentAgentId == _app.MainAgent?.Id)
        {
            if (_bridge is null)
            {
                Conversation.AddNotice("无活动桥接，无法保存归档。");
                return null;
            }
            return new ReflectionTarget(IsMainAgent: true, ArchiveId: null);
        }

        // 3) 其他
        if (_currentAgentId != Guid.Empty)
            Conversation.AddNotice("该节点非主 agent 且未归档：请选中主 agent 或归档节点再发起反思。");
        else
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
                AgentType = entry.AgentType,
                LastArchivedAt = entry.LastArchivedAt,
                LatestArchiveId = entry.LatestArchiveId,
                IsAuto = entry.IsAuto,
            });
        }
    }

    /// <summary>切换到新建 Agent 菜单（进入前刷新入口 Role 列表）。</summary>
    public void ShowNewAgentMenu()
    {
        RefreshEntryRoles();
        ViewMode = MainViewMode.NewAgentMenu;
    }

    /// <summary>从新建菜单返回主界面。</summary>
    public void BackToHomeFromNewMenu()
    {
        ViewMode = MainViewMode.Home;
    }

    /// <summary>从对话视图返回主界面（归档当前主 agent + 销毁 + 刷新列表）。</summary>
    public void ReturnToHome()
    {
        if (_bridge is null || _app is null) return;

        // 归档当前主 agent
        var archiveId = _bridge.SaveMainAgent();
        if (archiveId is not null)
            HomeStatusMessage = $"已保存，存档 ID: {archiveId}";

        // 清理子 VM 订阅
        AgentTree.Shutdown();
        Conversation.Shutdown();
        Inspector.Shutdown();
        _bridge.SignalEmitted -= OnSignal;

        // 跟随模式：离开对话视图时销毁控制器（退订内核事件）
        _followMode?.Dispose();
        _followMode = null;

        // 销毁主 agent
        _app.Shutdown();
        _bridge = null;

        // 刷新归档列表
        RefreshArchiveList();

        // 切换到主界面
        ViewMode = MainViewMode.Home;
    }

    /// <summary>查看归档（打开归档查看器，不激活运行）。</summary>
    public void ViewArchive(MainAgentArchiveItem item, Window parentWindow)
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
            // 激活：LoadMainAgent + Bridge.Start（ActivateMainAgentArchive 内部完成）
            _app.ActivateMainAgentArchive(id, CreateAvaloniaBridge, _cts.Token);
            // 初始化 VM 订阅 + 刷新树 + 切换视图（不再 Start，已由 ActivateMainAgentArchive 完成）
            _bridge = (AvaloniaBridgeModule)_app.Bridge!;
            AttachToBridge();
            _bridge.RefreshTree();
            // F-修复：激活归档后自动选中主 agent 节点——SelectAgent 触发 HistoryLoadedSignal/AgentInfoSignal
            if (_app.MainAgent is { IsDestroyed: false } main)
                _bridge.SelectAgent(main.Id, false, null);
            ViewMode = MainViewMode.Conversation;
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

    /// <summary>激活归档（激活读档进入对话视图）。</summary>
    public void ActivateArchive(MainAgentArchiveItem item)
    {
        if (_app is null) return;
        var archiveId = item.LatestArchiveId;
        if (string.IsNullOrEmpty(archiveId)) return;

        try
        {
            // ActivateMainAgentArchive 内部完成 Shutdown + LoadMainAgent + Bridge.Start
            _app.ActivateMainAgentArchive(archiveId, _ => new AvaloniaBridgeModule(), _cts.Token);
        }
        catch (Exception)
        {
            return;
        }

        // 初始化 VM 订阅 + 刷新树 + 切换视图（不再 Start，已由 ActivateMainAgentArchive 完成）
        _bridge = (AvaloniaBridgeModule)_app.Bridge!;
        AttachToBridge();
        _bridge.RefreshTree();
        // F-修复：激活归档后自动选中主 agent 节点——SelectAgent 触发 HistoryLoadedSignal/AgentInfoSignal
        if (_app.MainAgent is { IsDestroyed: false } main)
            _bridge.SelectAgent(main.Id, false, null);
        ViewMode = MainViewMode.Conversation;
    }

    /// <summary>删除归档。</summary>
    public void DeleteArchive(MainAgentArchiveItem item)
    {
        if (_app is null) return;
        var success = _app.DeleteMainAgentArchive(item.AgentId);
        if (success)
        {
            ArchiveItems.Remove(item);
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

    /// <summary>新建菜单选择入口 Role：创建主 Agent 并切换到对话视图（PhaseConfig 注册已下沉 CreateMainAgent）。</summary>
    public void SelectEntryRole(string roleId)
    {
        if (_app is null) return;
        // m-13：Get 返回 null（资产重载后 Role 可能已移除）不再抛异常直达 UI——回主界面并提示
        var roleDef = RoleDefinitionRegistry.Get(roleId);
        if (roleDef is null)
        {
            HomeStatusMessage = $"入口 Role '{roleId}' 已不存在，请刷新后重试。";
            ReturnToHome();
            return;
        }
        _app.CreateMainAgent(
            roleDefinitionId: roleDef.RoleId,
            bridgeFactory: _ => new AvaloniaBridgeModule());
        StartConversationView();
    }

    /// <summary>切换到对话视图：获取桥接 + 子 VM 订阅 + 启动桥接 + 隐藏菜单。</summary>
    private void StartConversationView()
    {
        _bridge = (AvaloniaBridgeModule)_app!.Bridge!;

        // 三子 VM 订阅信号
        AttachToBridge();

        // 启动流程
        _bridge.Start(_cts.Token);

        // 初始树快照
        _bridge.RefreshTree();

        // 切换视图
        ViewMode = MainViewMode.Conversation;
    }

    /// <summary>将三子 VM 订阅到桥接信号（不含 Start，供激活路径复用，避免双重 Start）。</summary>
    private void AttachToBridge()
    {
        AgentTree.Initialize(_bridge!);
        Conversation.Initialize(_bridge!);
        Inspector.Initialize(_bridge!);
        _bridge!.SignalEmitted += OnSignal;

        // 跟随模式：进入对话视图创建控制器（与对话视图生命周期绑定），启用时立即聚焦当前活跃委托链
        if (_app?.MainAgent is { } mainAgent)
        {
            _followMode?.Dispose();
            _followMode = new FollowModeController(AgentTree, mainAgent);
            _followMode.SetEnabled(IsFollowModeEnabled);
        }
    }

    public void Shutdown()
    {
        _followMode?.Dispose();
        _followMode = null;
        AgentTree.Shutdown();
        Conversation.Shutdown();
        Inspector.Shutdown();
        if (_bridge is not null)
            _bridge.SignalEmitted -= OnSignal;
        // m-12：对称取消 AssetsReloaded 订阅（Initialize 中 +=），避免应用存活期内重复订阅/泄漏
        if (_app is not null)
            _app.Assets.AssetsReloaded -= OnAssetsReloaded;
        _cts.Cancel();
        _app?.Shutdown();
    }
}

/// <summary>主窗口视图模式（三态）。</summary>
public enum MainViewMode
{
    Home,
    NewAgentMenu,
    Conversation,
}

/// <summary>主 agent 归档列表项 DTO（UI 层）。</summary>
public sealed class MainAgentArchiveItem
{
    public Guid AgentId { get; init; }
    public string DisplayName { get; init; } = "";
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
                if (old is not null)
                    old.IsSelected = false;
                if (_selectedNode is not null)
                    _selectedNode.IsSelected = true;
                SelectedNodeChanged?.Invoke(value);
            }
        }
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

        // 首次无选中：自动选中第一个根节点（主 agent）
        if (newSelected is null && Nodes.Count > 0)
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
                RaisePropertyChanged(nameof(IsIdle));
                RaisePropertyChanged(nameof(IsArchivedInterrupted));
                RaisePropertyChanged(nameof(IsArchivedReported));
                RaisePropertyChanged(nameof(IsInDelegation)); // S6
                RaisePropertyChanged(nameof(CanInterrupt));   // S6
            }
        }
    }
    private AgentNodeState _state;

    /// <summary>归档原因（S6/R3：仅归档节点非空）。</summary>
    public ArchiveReasonKind? ArchiveReason { get; }

    /// <summary>是否为活跃态（供 axaml 圆点指示器样式绑定）。</summary>
    public bool IsActive => State == AgentNodeState.Active;

    /// <summary>是否为空闲态（供 axaml 样式绑定）。</summary>
    public bool IsIdle => State == AgentNodeState.Idle;

    /// <summary>S6：是否在委托中（有活跃子节点 或 有活跃内部委托）。父 agent 委托中时中断按钮禁用。</summary>
    public bool IsInDelegation => Children.Any(c => c.IsActive) || HasActiveInternalDelegation;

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
    public bool CanInterrupt => IsActive && !IsInDelegation && !IsTempAgent;

    /// <summary>FQ4：树重建后刷新计算属性通知（Children 填充后由父节点调用）。</summary>
    public void RefreshComputedProperties()
    {
        RaisePropertyChanged(nameof(IsInDelegation));
        RaisePropertyChanged(nameof(CanInterrupt));
        RaisePropertyChanged(nameof(HasActiveInternalDelegation));
    }

    /// <summary>是否为运行时中断归档（供 axaml 样式绑定）。</summary>
    public bool IsArchivedInterrupted => IsArchived && ArchiveReason == ArchiveReasonKind.RuntimeInterrupted;

    /// <summary>是否为完成汇报归档（供 axaml 样式绑定）。</summary>
    public bool IsArchivedReported => IsArchived && ArchiveReason == ArchiveReasonKind.ReportSubmitted;

    /// <summary>是否为归档主 agent（无父委托，可激活）。归档节点 AgentId==Guid.Empty 表示递归归档子节点，不可激活。</summary>
    public bool IsActivatableArchive => IsArchived && AgentId != Guid.Empty;

    /// <summary>节点唯一键（用于选中恢复：活跃用 agentId，归档用 archiveId）。</summary>
    public string NodeKey => IsArchived ? ArchiveId! : AgentId.ToString("N");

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

    public ObservableCollection<ChatItemViewModel> Items { get; } = new();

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
        Items.Clear();
    }

    private void OnSignal(UiSignal signal)
    {
        switch (signal)
        {
            case AgentSelectedSignal sel:
                _currentAgentId = sel.AgentId;
                _streamingItem = null;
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

            case StreamStartSignal:
                if (signal.AgentId == _currentAgentId)
                {
                    _streamingItem = new ChatItemViewModel
                    {
                        Kind = ChatKind.Content,
                        Text = string.Empty,
                        Timestamp = DateTime.Now,
                        IsThinkingExpanded = true, // S2：流式时思考展开
                    };
                    Items.Add(_streamingItem);
                }
                break;

            case StreamChunkSignal chunk:
                if (chunk.AgentId == _currentAgentId && _streamingItem is not null
                    && _bridge is not null)
                {
                    switch (chunk.Chunk.Type)
                    {
                        case UiStreamChunkType.Thinking:
                            // S2：思考 chunk 追加到 _streamingItem.ThinkingText（不再创建独立条目）
                            _streamingItem.ThinkingText += chunk.Chunk.Content;
                            break;

                        case UiStreamChunkType.Reset:
                            // 网络波动重试：清空已显示内容，重试内容从头渲染
                            _streamingItem.Text = string.Empty;
                            _streamingItem.ThinkingText = string.Empty;
                            break;

                        default:
                            _streamingItem.Text += chunk.Chunk.Content;
                            break;
                    }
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
                    _streamingItem = null;
                    AddNotice("请求已中断");
                }
                break;

            case ErrorSignal error:
                if (error.AgentId == _currentAgentId)
                {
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
        set => SetProperty(ref _text, value);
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
                RaisePropertyChanged(nameof(HasThinking));
        }
    }

    /// <summary>S2：是否有思考内容（为空时隐藏思考区域）。</summary>
    public bool HasThinking => !string.IsNullOrEmpty(ThinkingText);

    /// <summary>S2：思考区域展开/折叠状态（流式时 true，历史加载时 false）。</summary>
    private bool _isThinkingExpanded;
    public bool IsThinkingExpanded
    {
        get => _isThinkingExpanded;
        set
        {
            if (SetProperty(ref _isThinkingExpanded, value))
                RaisePropertyChanged(nameof(ThinkingArrow));
        }
    }

    /// <summary>S2：箭头字符（展开 ▼ / 折叠 ▶）。</summary>
    public string ThinkingArrow => IsThinkingExpanded ? "▼" : "▶";

    /// <summary>是否有工具调用（供 axaml IsVisible 绑定）。</summary>
    public bool HasToolCall => !string.IsNullOrEmpty(ToolName);

    /// <summary>工具显示名（供 axaml 绑定）。</summary>
    public string ToolDisplay => string.IsNullOrEmpty(ToolName) ? "" : $"工具: {ToolName}";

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
                // agent 变为活跃态时取消编辑（运行中不可编辑）
                if (_selectedAgentId != Guid.Empty)
                {
                    var state = _bridge?.GetDisplayState(_selectedAgentId);
                    if (state == AgentNodeState.Active)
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
