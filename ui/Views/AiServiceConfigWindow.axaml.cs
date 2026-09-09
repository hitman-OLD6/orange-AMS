using Avalonia.Controls;
using Avalonia.Interactivity;

using Orange.Ams.UI.ViewModels;

namespace Orange.Ams.UI.Views;

/// <summary>AI 服务配置面板——服务列表（可用 + 禁用区）+ 编辑 + 禁用/恢复/复制。</summary>
public partial class AiServiceConfigWindow : Window
{
    private AiServiceConfigViewModel? _vm;

    public AiServiceConfigWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _vm = DataContext as AiServiceConfigViewModel;
    }

    private void Edit_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button btn && btn.DataContext is AiServiceFileItem item)
            _vm.SelectAvailable(item);
    }

    private void Disable_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button btn && btn.DataContext is AiServiceFileItem item)
        {
            _vm.SelectAvailable(item);
            _vm.DisableSelected();
        }
    }

    private void Copy_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button btn && btn.DataContext is AiServiceFileItem item)
        {
            _vm.SelectAvailable(item);
            _vm.CopySelected();
        }
    }

    private void Restore_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button btn && btn.DataContext is AiServiceFileItem item)
        {
            _vm.SelectDisabled(item);
            _vm.RestoreSelected();
        }
    }
}
