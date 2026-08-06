using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Orange.Ams.UI.Signals;
using Orange.Ams.UI.ViewModels;
using Orange.Ams.UI.Views;

namespace Orange.Ams.UI;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _vm;
    private bool _isStickToBottom; // 默认不黏底；滚到底部后启用，上滚即取消

    public MainWindow()
    {
        InitializeComponent();
        ChatScroll.ScrollChanged += ChatScroll_ScrollChanged;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _vm = DataContext as MainWindowViewModel;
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

    /// <summary>点击对话条目：转发到桥接 SelectChatItem 门户（替代原 ListBox SelectionChanged）。</summary>
    private void ChatItem_Tapped(object? sender, TappedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Border b && b.DataContext is ChatItemViewModel item)
        {
            _vm.SelectChatItem(item);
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

    /// <summary>黏底跟随：内容增长时若黏底则滚到底；纯滚动时按是否到底更新黏底标记。</summary>
    private void ChatScroll_ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentDelta.Y != 0)
        {
            // 内容大小变化（流式追加 / 新增条目）
            if (e.OffsetDelta.Y < -0.5)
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

    /// <summary>R3：复制按钮：将条目拼接文本（正文+思考+工具）写入系统剪贴板。</summary>
    private async void CopyButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is ChatItemViewModel item)
        {
            var text = item.CopyText;
            if (!string.IsNullOrEmpty(text))
            {
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard is not null)
                    await clipboard.SetTextAsync(text);
            }
        }
    }

    /// <summary>R3：撤回按钮（N-14：改为明确的"暂不可用"提示，替代空实现死代码）。</summary>
    private void WithdrawButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            _vm.Conversation.AddNotice("撤回功能暂未开放。");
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

    /// <summary>思考区滚动条黏底：拖到底启用、移动取消；流式思考追加内容时若黏底则跟随底部。</summary>
    private void ThinkingScroll_ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;
        if (e.ExtentDelta.Y != 0)
        {
            // 内容大小变化（流式思考追加 / 展开折叠）：用户同时上滚则取消黏底，否则黏底跟随
            if (e.OffsetDelta.Y < -0.5)
                SetThinkingStick(sv, false);
            else if (GetThinkingStick(sv))
                sv.ScrollToEnd();
        }
        else
        {
            // 纯滚动位置变化（用户拖动 / 滚轮）：按是否到底更新黏底标记
            SetThinkingStick(sv, IsAtScrollBottom(sv));
        }
    }

    /// <summary>思考区是否已在底部（2 像素容差）。</summary>
    private static bool IsAtScrollBottom(ScrollViewer sv)
        => sv.ScrollBarMaximum.Y - sv.Offset.Y < 2.0;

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

    /// <summary>思考区滚动条黏底状态（按 ScrollViewer 实例存储）。</summary>
    private static readonly AvaloniaProperty<bool> ThinkingStickToBottomProperty =
        AvaloniaProperty.RegisterAttached<MainWindow, ScrollViewer, bool>("ThinkingStickToBottom", false);

    private static bool GetThinkingStick(ScrollViewer sv)
        => (bool)sv.GetValue(ThinkingStickToBottomProperty)!;

    private static void SetThinkingStick(ScrollViewer sv, bool value)
        => sv.SetValue(ThinkingStickToBottomProperty, value);

    /// <summary>S7：点击左栏中断按钮。阻止冒泡到 TreeView SelectionChanged。</summary>
    private void InterruptButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        // 处理器挂在 Border 上（MainWindow.axaml: Border.interrupt-btn），sender 恒为 Border；
        // 防御性兼容 TextBlock 来源，统一按 DataContext 取 AgentNodeViewModel。
        if (sender is Control c && c.DataContext is AgentNodeViewModel node)
        {
            _vm.InterruptAgent(node.AgentId);
            e.Handled = true; // 阻止冒泡到 TreeView 选中
        }
    }

    // ═══════════════════════════════════════════
    //  主界面事件（归档列表 + 新建菜单）
    // ═══════════════════════════════════════════

    /// <summary>点击归档列表项内容区：打开归档查看器。</summary>
    private void ArchiveItemView_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button btn && btn.DataContext is MainAgentArchiveItem item)
        {
            _vm.ViewArchive(item, this);
        }
    }

    /// <summary>点击"激活"按钮（归档列表项内）：激活归档主 agent。</summary>
    private void ActivateArchiveItem_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button btn && btn.DataContext is MainAgentArchiveItem item)
        {
            _vm.ActivateArchive(item);
        }
        e.Handled = true; // 阻止冒泡到 ArchiveItem_Tapped
    }

    /// <summary>点击"删除"按钮（归档列表项内）：删除归档。</summary>
    private void DeleteArchiveItem_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button btn && btn.DataContext is MainAgentArchiveItem item)
        {
            _vm.DeleteArchive(item);
        }
        e.Handled = true; // 阻止冒泡到 ArchiveItem_Tapped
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
}
