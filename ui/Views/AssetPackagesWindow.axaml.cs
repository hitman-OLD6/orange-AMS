using Avalonia.Controls;
using Avalonia.Interactivity;

using Orange.Ams.UI.ViewModels;

namespace Orange.Ams.UI.Views;

public partial class AssetPackagesWindow : Window
{
    private AssetPackagesViewModel? _vm;

    public AssetPackagesWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _vm = DataContext as AssetPackagesViewModel;
    }

    /// <summary>切换激活版本。</summary>
    private void ActivateVersion_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button btn && btn.DataContext is AssetVersionItem item)
        {
            _vm.ActivateVersion(item.Id);
        }
    }

    /// <summary>加载资产包。</summary>
    private void LoadPackage_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button btn && btn.DataContext is AssetPackageItem item)
        {
            _vm.LoadPackage(item.Id);
        }
    }

    /// <summary>卸载资产包。</summary>
    private void UnloadPackage_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button btn && btn.DataContext is AssetPackageItem item)
        {
            _vm.UnloadPackage(item.Id);
        }
    }

    /// <summary>上移资产包。</summary>
    private void MoveUp_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button btn && btn.DataContext is AssetPackageItem item)
        {
            _vm.MoveUp(item.Id);
        }
    }

    /// <summary>下移资产包。</summary>
    private void MoveDown_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (sender is Button btn && btn.DataContext is AssetPackageItem item)
        {
            _vm.MoveDown(item.Id);
        }
    }

    /// <summary>关闭窗口。</summary>
    private void CloseButton_Click(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
