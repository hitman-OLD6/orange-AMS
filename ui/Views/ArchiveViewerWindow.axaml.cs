using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

using Orange.Ams.UI.ViewModels;

namespace Orange.Ams.UI.Views;

public partial class ArchiveViewerWindow : Window
{
    private ArchiveViewerViewModel? _vm;

    public ArchiveViewerWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _vm = DataContext as ArchiveViewerViewModel;
    }

    /// <summary>关闭窗口：调 ViewModel.Close() 销毁孤儿 agent。</summary>
    private void Window_Closing(object? sender, WindowClosingEventArgs e)
    {
        _vm?.Close();
    }

    /// <summary>点击对话条目：选中。</summary>
    private void ChatItem_Tapped(object? sender, TappedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Border b && b.DataContext is ChatItemViewModel item)
        {
            _vm.SelectedItem = item;
        }
    }

    /// <summary>点击"编辑"按钮：进入编辑器。</summary>
    private void EditButton_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.BeginEditSelected();
    }

    /// <summary>S7/R6：点击"激活"按钮：激活主 agent 归档。</summary>
    private void ActivateButton_Click(object? sender, RoutedEventArgs e)
    {
        _vm?.ActivateArchive();
    }
}
