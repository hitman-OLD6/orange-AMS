using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Orange.Ams.UI.Rendering;
using Orange.Ams.UI.Signals;
using Orange.Ams.UI.ViewModels;
using Orange.Ams.UI.Views;

namespace Orange.Ams.UI;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _vm;
    private bool _isStickToBottom; // 默认不黏底；滚到底部后启用，上滚即取消
    private Guid _uiCurrentAgentId; // UI 层当前 agent（滚动记录键，覆盖用户手动 + 跟随模式 + 内核同步全路径）
    private bool _pendingRestore; // 待恢复滚动记录标志（切换 agent 后内容重建完成时执行）
    private readonly Dictionary<Guid, ScrollRecord> _scrollRecords = new();

    public MainWindow()
    {
        InitializeComponent();
        ChatScroll.ScrollChanged += ChatScroll_ScrollChanged;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null)
            _vm.PropertyChanged -= Vm_PropertyChanged;
        _vm = DataContext as MainWindowViewModel;
        if (_vm is not null)
            _vm.PropertyChanged += Vm_PropertyChanged;
    }

    /// <summary>VM 属性变化：CurrentAgentId 变化 -> 保存旧记录 + 标记待恢复（滚动记录键切换）。</summary>
    private void Vm_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainWindowViewModel.CurrentAgentId) || _vm is null) return;

        var newId = _vm.CurrentAgentId;
        if (newId == _uiCurrentAgentId) return;

        // 保存当前 agent 的记录（若有）
        SaveScrollRecord(_uiCurrentAgentId);

        _uiCurrentAgentId = newId;
        if (newId == Guid.Empty)
        {
            // 无会话（归档/空选）：不恢复，等待下一次有效切换
            _pendingRestore = false;
            return;
        }

        // 新 agent 切入：内容将重建（HistoryLoadedSignal），标记待恢复；先滚到底兜底黏底
        _pendingRestore = true;
        ChatScroll.ScrollToEnd();
    }

    /// <summary>保存指定 agent 的滚动记录（从当前滚动状态）。</summary>
    private void SaveScrollRecord(Guid agentId)
    {
        if (agentId == Guid.Empty) return;
        var offsetFromBottom = Math.Max(0, ChatScroll.ScrollBarMaximum.Y - ChatScroll.Offset.Y);
        _scrollRecords[agentId] = new ScrollRecord(offsetFromBottom, _isStickToBottom);
    }

    /// <summary>恢复指定 agent 的滚动记录（底部锚定）。</summary>
    private void RestoreScrollRecord(Guid agentId)
    {
        if (agentId == Guid.Empty) return;
        if (_scrollRecords.TryGetValue(agentId, out var record))
        {
            if (record.OffsetFromBottom <= 0.5)
            {
                // 记录在底部 -> 滚到底 + 黏底
                _isStickToBottom = true;
                ChatScroll.ScrollToEnd();
            }
            else
            {
                // 距底 > 0 -> 底部锚定恢复：滚到底再上移距底距离
                ChatScroll.ScrollToEnd();
                var offset = ChatScroll.ScrollBarMaximum.Y - record.OffsetFromBottom;
                ChatScroll.Offset = ChatScroll.Offset.WithY(Math.Max(0, offset));
                _isStickToBottom = false;
            }
        }
        else
        {
            // 首次切入：初始化 0 + 黏底
            _isStickToBottom = true;
            ChatScroll.ScrollToEnd();
        }
    }

    private void TreeView_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_vm is null) return;
        var tv = sender as TreeView;
        if (tv?.SelectedItem is AgentNodeViewModel node)
        {
            // 设置 SelectedNode -> SelectedNodeChanged 事件 -> 主 VM 调门户 SelectAgent
            _vm.AgentTree.SelectedNode = node;
        }
        else if (tv?.SelectedItem is null)
        {
            _vm.AgentTree.SelectedNode = null;
        }
    }

    /// <summary>点击对话条目：转发到桥接 SelectChatItem 门户（替代原 ListBox SelectionChanged）。
    /// 单选互斥：同时清 TreeView 原生选中高亮（SelectedItem=null 触发 SelectionChanged(null)，
    /// 此时 VM 层 ClearSelectionVisual 已将 SelectedNode 置 null，setter 幂等不触发全量清空）。</summary>
    private void ChatItem_Tapped(object? sender, TappedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Border b && b.DataContext is ChatItemViewModel item)
        {
            _vm.SelectChatItem(item);
            AgentTreeView.SelectedItem = null; // 清除树节点原生选中高亮（不触达 OnSelectedNodeChanged(null) 全量清空）
        }
    }

    /// <summary>点击可编辑模块按钮：转发到主 VM SelectModule。</summary>
    private void ModuleButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button btn && btn.DataContext is EditableModuleDto module)
        {
            _vm.SelectModule(module);
        }
    }

    /// <summary>点击"编辑"按钮（监视器内）：驱动消息条目编辑入口。</summary>
    private void EditItemButton_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.EditSelectedChatItem();
    }

    /// <summary>点击"删除条目"按钮（监视器内）：弹出确认框后删除消息条目。</summary>
    private async void DeleteItemButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;

        var confirmed = await ShowDeleteConfirmDialog();
        if (confirmed)
            _vm.DeleteSelectedChatItem();
    }

    /// <summary>点击可删除模块按钮：弹出确认框（含删除影响提示）后删除模块。</summary>
    private async void DeletableModuleButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is not Button { DataContext: DeletableModuleDto module }) return;

        var confirmed = await ShowDeleteModuleConfirmDialog(module.DisplayName);
        if (confirmed)
            _vm.DeleteModule(module);
    }

    /// <summary>可删除模块的轻量二次确认窗口：返回 true 表示用户确认删除。按模块类型提示删除影响。</summary>
    private Task<bool> ShowDeleteModuleConfirmDialog(string displayName)
    {
        var tcs = new TaskCompletionSource<bool>();

        // 委托后端类模块提示子 agent + 归档影响
        var isBackend = displayName.Contains("委托后端");
        var text = isBackend
            ? $"确定删除模块「{displayName}」？将递归销毁其子 agent 并清除归档，此操作不可撤销。"
            : $"确定删除模块「{displayName}」？此操作不可撤销。";

        var textBlock = new TextBlock
        {
            Text = text,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(0, 0, 0, 12),
        };

        var okButton = new Button { Content = "确定", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        var cancelButton = new Button { Content = "取消", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };

        var buttonPanel = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Children = { okButton, cancelButton },
        };

        var panel = new StackPanel
        {
            Margin = new Avalonia.Thickness(16),
            Spacing = 8,
            Children = { textBlock, buttonPanel },
        };

        var window = new Window
        {
            Title = "确认删除模块",
            Width = 360,
            Height = 150,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel,
            CanResize = false,
        };

        okButton.Click += (_, _) => { tcs.TrySetResult(true); window.Close(); };
        cancelButton.Click += (_, _) => { tcs.TrySetResult(false); window.Close(); };

        window.ShowDialog(this);
        return tcs.Task;
    }

    /// <summary>轻量二次确认窗口：返回 true 表示用户确认删除。</summary>
    private Task<bool> ShowDeleteConfirmDialog()
    {
        var tcs = new TaskCompletionSource<bool>();

        var textBlock = new TextBlock
        {
            Text = "确定删除此条目？此操作不可撤销。",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(0, 0, 0, 12),
        };

        var okButton = new Button { Content = "确定", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        var cancelButton = new Button { Content = "取消", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };

        var buttonPanel = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Children = { okButton, cancelButton },
        };

        var panel = new StackPanel
        {
            Margin = new Avalonia.Thickness(16),
            Spacing = 8,
            Children = { textBlock, buttonPanel },
        };

        var window = new Window
        {
            Title = "确认删除",
            Width = 320,
            Height = 140,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel,
            CanResize = false,
        };

        okButton.Click += (_, _) => { tcs.TrySetResult(true); window.Close(); };
        cancelButton.Click += (_, _) => { tcs.TrySetResult(false); window.Close(); };

        window.ShowDialog(this);
        return tcs.Task;
    }

    /// <summary>点击"保存"按钮：归档主 agent 树。</summary>
    private void SaveAgentButton_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.SaveMainAgent();
    }

    /// <summary>S6/R6：点击"激活"按钮：激活当前归档主 agent。</summary>
    private void ActivateArchiveButton_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.ActivateSelectedArchive();
    }

    /// <summary>S7/R4：点击"打开归档"按钮：弹出 OpenFileDialog 选择存档文件 -> 打开归档查看器。</summary>
    private async void OpenArchiveButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            await _vm.OpenArchiveForView(this);
    }

    /// <summary>黏底跟随：内容增长时若黏底则滚到底；纯滚动时按是否到底更新黏底标记。
    /// 同时持续保存当前 agent 滚动记录（S3：避免切走帧丢失）；内容变化分支检测 pending 恢复。</summary>
    private void ChatScroll_ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        // 持续保存：当前有会话时每次都写记录（距底距离 + 黏底标记）
        if (_uiCurrentAgentId != Guid.Empty)
            SaveScrollRecord(_uiCurrentAgentId);

        if (e.ExtentDelta.Y != 0)
        {
            // 内容大小变化（流式追加 / 新增条目 / 历史重建）
            if (_pendingRestore)
            {
                // 切换 agent 后内容重建完成：布局后恢复目标记录
                _pendingRestore = false;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_uiCurrentAgentId != Guid.Empty)
                        RestoreScrollRecord(_uiCurrentAgentId);
                }, DispatcherPriority.Background);
            }
            else if (e.OffsetDelta.Y < -0.5)
            {
                // 用户同时上滚 -> 取消黏底
                _isStickToBottom = false;
            }
            else if (_isStickToBottom)
            {
                ChatScroll.ScrollToEnd();
            }
        }
        else
        {
            // 纯滚动位置变化（用户拖动 / 滚轮）
            _isStickToBottom = IsAtBottom();
        }

        // R2：更新回底按钮可见性（非黏底显示、黏底隐藏）
        UpdateBackToBottomVisibility();
    }

    /// <summary>R2：点击回底按钮——滚到底 + 启用黏底（ScrollToEnd 触发 ScrollChanged 后按钮自动隐藏）。</summary>
    private void BackToBottomButton_Click(object? sender, RoutedEventArgs e)
    {
        _isStickToBottom = true;
        ChatScroll.ScrollToEnd();
    }

    /// <summary>R2：更新回底按钮可见性——非黏底（离底）显示，黏底（到底）隐藏。</summary>
    private void UpdateBackToBottomVisibility()
    {
        BackToBottomButton.IsVisible = !IsAtBottom();
    }

    /// <summary>当前是否在底部（2 像素容差）。</summary>
    private bool IsAtBottom()
        => ChatScroll.ScrollBarMaximum.Y - ChatScroll.Offset.Y < 2.0;

    private void SubmitButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        _ = _vm.SubmitAsync(_vm.InputText);
    }

    /// <summary>S3/R2：点击思考头行切换展开/折叠。展开时锚定条目顶部（防止黏底 ScrollToEnd 把条目顶到视口上方）。</summary>
    private void ThinkingHeader_Tapped(object? sender, TappedEventArgs e)
    {
        if (sender is Grid g && g.DataContext is ChatItemViewModel item)
        {
            var expanding = !item.IsThinkingExpanded;
            // R2：展开前记录锚定数据（条目顶部内容坐标 + 当前滚动偏移）
            double offsetBefore = ChatScroll.Offset.Y;
            double topBefore = GetItemTopInContent(g);
            item.IsThinkingExpanded = expanding;
            if (expanding)
            {
                // R2：展开默认展示开头——思考区滚回顶部 + 关闭黏底
                ResetThinkingScroll(g);
                if (!double.IsNaN(topBefore))
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        var off = ChatScroll.Offset;
                        // 条目顶部在视口上方 -> 对齐视口顶（可从头看）；否则恢复展开前偏移（抵消黏底 ScrollToEnd）
                        ChatScroll.Offset = off.WithY(topBefore < offsetBefore ? topBefore : offsetBefore);
                    }, DispatcherPriority.Background);
                }
            }
            e.Handled = true; // 阻止冒泡到 ChatItem_Tapped
        }
    }

    /// <summary>R1：点击工具调用折叠头——切换参数/结果展开状态。阻止冒泡到 ChatItem_Tapped。</summary>
    private void ToolHeader_Tapped(object? sender, TappedEventArgs e)
    {
        if (sender is Grid g && g.DataContext is ChatItemViewModel item)
        {
            item.IsToolExpanded = !item.IsToolExpanded;
            e.Handled = true;
        }
    }

    /// <summary>条目顶部在 ChatScroll 内容坐标中的 Y（供展开锚定）。找不到卡片时返回 NaN。</summary>
    private double GetItemTopInContent(Control child)
    {
        var card = child;
        while (card is not null && !(card is Border b && b.Classes.Contains("chat-card")))
            card = card.Parent as Control;
        if (card is null) return double.NaN;
        // 相对视口位置 + 滚动偏移 = 内容坐标（规避 ItemsControl Margin 偏差）
        var p = card.TranslatePoint(new Point(0, 0), ChatScroll);
        return p is null ? double.NaN : p.Value.Y + ChatScroll.Offset.Y;
    }

    /// <summary>R3：复制按钮：将条目拼接文本（正文+思考+工具）写入系统剪贴板。
    /// 剪贴板持久化：写后立即 FlushAsync，保证源进程退出后内容仍可粘贴（OLE 延迟渲染需 flush 落盘）。</summary>
    private async void CopyButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is ChatItemViewModel item)
        {
            var text = item.CopyText;
            if (!string.IsNullOrEmpty(text))
            {
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard is not null)
                {
                    await clipboard.SetTextAsync(text);
                    // 剪贴板持久化（见 Ams/ui/CONTEXT.md）：非 Windows 平台 FlushAsync 为 no-op
                    await clipboard.FlushAsync();
                }
            }
        }
    }

    /// <summary>R3：操作按钮 Tapped 拦截，防止冒泡触发条目选中。</summary>
    private void ChatActionButton_Tapped(object? sender, TappedEventArgs e)
    {
        e.Handled = true;
    }

    /// <summary>思考区内部滚动：滚到顶/底边缘时吞掉滚轮事件，防止继续滚动父级对话列表。</summary>
    private void ThinkingScroll_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (sender is ScrollViewer sv)
        {
            var atTop = sv.Offset.Y <= 0;
            var atBottom = sv.ScrollBarMaximum.Y - sv.Offset.Y <= 0.5;
            if ((e.Delta.Y > 0 && atTop) || (e.Delta.Y < 0 && atBottom))
                e.Handled = true;
        }
    }

    /// <summary>思考区黏底宽限（距底小于此值即视为在底部维持黏底；思考区 MaxHeight=160，40px 约为视口高 25%）。</summary>
    private const double ThinkingStickyTolerance = 40.0;

    /// <summary>思考区滚动条黏底：拖到底启用、移动取消；流式思考追加内容时若黏底则跟随底部。
    /// 宽限判定（R2）：距底小于宽限阈值即视为在底部，降低流式增长时手动滚轮启动黏底的难度。</summary>
    private void ThinkingScroll_ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;
        if (e.ExtentDelta.Y != 0)
        {
            // 内容大小变化（流式思考追加 / 展开折叠）：用户上滚超出宽限才取消黏底，否则黏底跟随
            if (e.OffsetDelta.Y < -0.5 && sv.ScrollBarMaximum.Y - sv.Offset.Y > ThinkingStickyTolerance)
                SetThinkingStick(sv, false);
            else if (GetThinkingStick(sv))
                sv.ScrollToEnd();
        }
        else
        {
            // 纯滚动位置变化（用户拖动 / 滚轮）：距底小于宽限即视为在底部（维持黏底）
            SetThinkingStick(sv, IsAtScrollBottom(sv));
        }
    }

    /// <summary>思考区是否已在底部（宽限容差 ThinkingStickyTolerance）。</summary>
    private static bool IsAtScrollBottom(ScrollViewer sv)
        => sv.ScrollBarMaximum.Y - sv.Offset.Y < ThinkingStickyTolerance;

    /// <summary>展开思考时重置思考区滚动：滚回顶部（offset 0）+ 关闭黏底。</summary>
    private void ResetThinkingScroll(Grid header)
    {
        if (header.Parent is not StackPanel sp) return;
        ScrollViewer? thinkingScroll = null;
        foreach (var child in sp.Children)
        {
            if (child is ScrollViewer sv) { thinkingScroll = sv; break; }
        }
        if (thinkingScroll is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            thinkingScroll.ScrollToHome();
            SetThinkingStick(thinkingScroll, false);
        }, DispatcherPriority.Background);
    }

    /// <summary>思考区滚动条黏底状态（按 ScrollViewer 实例存储）。默认 true（R2：流式思考默认黏底）；历史思考展开时 ResetThinkingScroll 关闭。</summary>
    private static readonly AvaloniaProperty<bool> ThinkingStickToBottomProperty =
        AvaloniaProperty.RegisterAttached<MainWindow, ScrollViewer, bool>("ThinkingStickToBottom", true);

    private static bool GetThinkingStick(ScrollViewer sv)
        => (bool)sv.GetValue(ThinkingStickToBottomProperty)!;

    private static void SetThinkingStick(ScrollViewer sv, bool value)
        => sv.SetValue(ThinkingStickToBottomProperty, value);

    /// <summary>
    /// R8：点击左栏单 agent Stop 按钮（仅 CanStop=true 可归档运行态显示）。
    /// R2：Button 控件内部拦截 Pointer 事件，点击不再触发 TreeView 条目选中（e.Handled 为防御保留）。
    /// </summary>
    private void InterruptButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        // 处理器挂在 Button 上（MainWindow.axaml: Button.interrupt-btn），sender 恒为 Button；
        // 防御性兼容 TextBlock 来源，统一按 DataContext 取 AgentNodeViewModel。
        if (sender is Control c && c.DataContext is AgentNodeViewModel node)
        {
            _vm.StopAgent(node.AgentId);
            e.Handled = true;
        }
    }

    /// <summary>
    /// R1：点击合并状态点+暂停按钮（Column 0）。运行中点击暂停；暂停态点击恢复（级联传播由桥接门户承担）。
    /// R2：Button 控件内部拦截 Pointer 事件，点击不触发 TreeView 条目选中。
    /// </summary>
    private void AgentPauseButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Control c && c.DataContext is AgentNodeViewModel node)
        {
            _vm.ToggleAgentPause(node.AgentId);
            e.Handled = true;
        }
    }

    /// <summary>R1：鼠标悬停合并按钮——运行中 agent 显示暂停图标 ‖（隐藏状态圆点）。</summary>
    private void AgentPauseButton_PointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Control c && c.DataContext is AgentNodeViewModel node)
            node.IsHovering = true;
    }

    /// <summary>R1：鼠标移出合并按钮——恢复状态圆点显示。</summary>
    private void AgentPauseButton_PointerExited(object? sender, PointerEventArgs e)
    {
        if (sender is Control c && c.DataContext is AgentNodeViewModel node)
            node.IsHovering = false;
    }

    /// <summary>R8：顶部"退出"菜单"立即退出"——全局同步中止并归档（根句柄 Stop + 项目级目录）。</summary>
    private void GlobalStop_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.GlobalStop();
    }

    /// <summary>R8：顶部"退出"菜单"完成当前任务后退出"——全局异步中断并归档（根句柄 Prestop，fire-and-forget）。</summary>
    private async void GlobalPrestop_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            await _vm.GlobalPrestop();
    }

    /// <summary>R8：顶部"退出"菜单"立即退出全部"——遍历所有 AT 全局 stop（同步中止 + 空闲后内核自动归档）。</summary>
    private void GlobalStopAll_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.GlobalStopAll();
    }

    /// <summary>R8：顶部"退出"菜单"完成全部任务后退出"——遍历所有 AT 全局 prestop（异步无损失）。</summary>
    private async void GlobalPrestopAll_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            await _vm.GlobalPrestopAll();
    }

    // ═══════════════════════════════════════════
    //  主界面事件（归档列表 + 新建菜单）
    // ═══════════════════════════════════════════

    /// <summary>点击激活 AT 条目：选中该 AT（进入 agent 树 + 对话视图）。</summary>
    private void AtItem_Tapped(object? sender, TappedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Border b && b.DataContext is AtItemViewModel item)
        {
            _vm.SelectAt(item.AtId);
            e.Handled = true;
        }
    }

    /// <summary>右键"销毁并归档"：销毁该激活 AT（stop+归档+销毁，移入下区）。</summary>
    private void DestroyAtItem_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is MenuItem mi && mi.DataContext is AtItemViewModel item)
        {
            _vm.DestroyAndArchiveAt(item.AtId);
        }
    }

    /// <summary>点击归档 AT 条目：打开归档查看器（只读浏览）。</summary>
    private void ArchivedAtItem_Tapped(object? sender, TappedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Border b && b.DataContext is AtItemViewModel item)
        {
            _vm.ViewArchivedAt(item, this);
            e.Handled = true;
        }
    }

    /// <summary>归档 AT"激活"按钮：激活 + 自动选中。</summary>
    private void ActivateArchivedAt_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button btn && btn.DataContext is AtItemViewModel item)
        {
            _vm.ActivateArchivedAt(item);
        }
        e.Handled = true;
    }

    /// <summary>归档 AT"删除"按钮：删除归档。</summary>
    private void DeleteArchivedAt_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button btn && btn.DataContext is AtItemViewModel item)
        {
            _vm.DeleteArchivedAt(item);
        }
        e.Handled = true;
    }

    /// <summary>
    /// 点击顶部"优化"菜单"反思..."（仅对话视图可用）：
    /// 解析反思目标 → 弹出反馈窗口收集用户反馈（问题提示 + skill 生成/优化指示）→ 带反馈发起反思。
    /// 取消弹窗则不发起反思（无副作用）。
    /// </summary>
    private async void ReflectionMenu_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;

        // 1. 解析反思目标（三分支：归档节点 / 主 agent / 其他；null 时 VM 已提示原因）
        var target = _vm.ResolveReflectionTarget();
        if (target is null) return;

        // 2. 弹出反馈窗口收集用户反馈（两字段均可空；取消返回 null）
        var feedback = await ReflectionFeedbackWindow.ShowAsync(this);
        if (feedback is null) return; // 用户取消——不发起反思、无副作用

        // 3. 合成问题提示（分区）并带反馈发起反思（主 agent 分支在此保存归档）
        _vm.StartReflection(target, feedback.BuildQuestionPrompt());
    }

    /// <summary>点击"新建 Agent"按钮：切换到新建菜单。</summary>
    private void NewAgentButton_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.ShowNewAgentMenu();
    }

    /// <summary>点击入口 Role 按钮（新建菜单）：按 RoleId 创建主 Agent。</summary>
    private void EntryRoleButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button btn && btn.DataContext is EntryRoleItem item)
        {
            _vm.SelectEntryRole(item.RoleId);
        }
    }

    /// <summary>点击"返回"按钮（新建菜单）：返回主界面。</summary>
    private void BackToHomeButton_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.BackToHomeFromNewMenu();
    }

    /// <summary>点击"返回"按钮（对话视图）：归档主 agent 并返回主界面。</summary>
    private void ReturnToHomeButton_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.ReturnToHome();
    }

    /// <summary>顶层菜单：重新加载资产（含版本号校对 + 三级校验）。</summary>
    private void ReloadAssets_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.ReloadAssets();
    }

    /// <summary>顶层菜单：打开资产包管理窗口（版本切换 / 资产包顺序调整）。</summary>
    private void AssetPackages_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.OpenAssetPackagesWindow(this);
    }

    /// <summary>顶层菜单：切换版本（打开资产包管理窗口并定位版本区）。</summary>
    private void SwitchVersion_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.OpenAssetPackagesWindow(this);
    }

    /// <summary>顶层菜单：重新加载配置（仅主界面可用）。</summary>
    private void ReloadConfig_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.ReloadConfig();
    }

    /// <summary>顶层菜单：重新加载 AI 服务（任意界面可用）。</summary>
    private void ReloadAiServices_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.ReloadAiServices();
    }

    /// <summary>顶层菜单：打开配置文件编辑面板（仅主界面可用）。</summary>
    private void EditConfig_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.OpenConfigEditWindow(this);
    }

    /// <summary>顶层菜单：打开 AI 服务配置面板（任意界面可用）。</summary>
    private void EditAiServices_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.OpenAiServiceConfigWindow(this);
    }
}

/// <summary>per-agent 滚动记录：距底距离（0 = 底部）+ 黏底标记。切换 agent 时保存/恢复。</summary>
public sealed record ScrollRecord(double OffsetFromBottom, bool StickToBottom);
