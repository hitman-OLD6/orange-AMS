using System.Collections.ObjectModel;

using Orange.Ams.App;
using Orange.Ams.Assets;

namespace Orange.Ams.UI.ViewModels;

/// <summary>
/// 资产包管理窗口 ViewModel（部分 5）：版本切换 + 资产包加载/卸载/顺序调整。
/// 只消费 AssetManager 只读查询 + 操作 API，不读内核注册表。
/// </summary>
public sealed class AssetPackagesViewModel : ViewModelBase
{
    private readonly OrangeApp _app;
    private readonly Action<string> _onVersionSwitched;

    /// <summary>已安装版本列表（UI 版本切换用）。</summary>
    public ObservableCollection<AssetVersionItem> Versions { get; } = new();

    /// <summary>已加载资产包列表（按注册表顺序）。</summary>
    public ObservableCollection<AssetPackageItem> Packages { get; } = new();

    /// <summary>可加载资产包 ID 列表（.ams/packages/ 未注册项）。</summary>
    public ObservableCollection<AssetPackageItem> AvailablePackages { get; } = new();

    /// <summary>操作提示消息。</summary>
    private string? _statusMessage;
    public string? StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public AssetPackagesViewModel(OrangeApp app, Action<string> onVersionSwitched)
    {
        _app = app;
        _onVersionSwitched = onVersionSwitched;
        Refresh();
    }

    /// <summary>刷新全部列表（版本 / 已加载包 / 可加载包）。</summary>
    public void Refresh()
    {
        Versions.Clear();
        foreach (var desc in _app.Assets.GetInstalledVersions())
        {
            Versions.Add(new AssetVersionItem
            {
                Id = desc.Manifest.Id,
                Name = desc.Manifest.Name,
                Version = desc.Manifest.Version,
                IsActive = string.Equals(desc.Manifest.Id, _app.Assets.ActiveVersionId, System.StringComparison.OrdinalIgnoreCase),
            });
        }

        Packages.Clear();
        foreach (var desc in _app.Assets.GetLoadedPackages())
        {
            Packages.Add(new AssetPackageItem
            {
                Id = desc.Manifest.Id,
                Name = desc.Manifest.Name,
                Version = desc.Manifest.Version,
            });
        }

        AvailablePackages.Clear();
        foreach (var id in _app.Assets.GetAvailablePackages())
        {
            AvailablePackages.Add(new AssetPackageItem
            {
                Id = id,
                Name = id,
                Version = "",
            });
        }
    }

    /// <summary>切换激活版本：成功后回调主 VM（提示 + 回主界面重建 agent）。</summary>
    public void ActivateVersion(string versionId)
    {
        AssetLoadResult result;
        try
        {
            result = _app.Assets.ActivateVersion(versionId);
        }
        catch (Exception ex)
        {
            StatusMessage = $"切换版本失败: {ex.Message}";
            return;
        }
        Refresh();
        // M-13：不检查结果则版本冲突/加载失败时仍回调"切换成功"（用户新建 Agent 见"无入口 Role"）。
        // 失败时展示问题并留在资产包窗口，不回调主 VM。
        if (!result.Succeeded)
        {
            StatusMessage = (result.NeedsRestart
                    ? "版本切换失败：需重启后生效\n"
                    : "版本切换失败:\n")
                + string.Join("\n", result.Issues.Select(i => i.Message));
            return;
        }
        StatusMessage = null;
        _onVersionSwitched(versionId);
    }

    /// <summary>加载资产包（写注册表 + Reload）。</summary>
    public void LoadPackage(string packageId)
    {
        var result = _app.Assets.LoadPackage(packageId);
        StatusMessage = result.Succeeded ? null : string.Join("\n", result.Issues.Select(i => i.Message));
        Refresh();
    }

    /// <summary>卸载资产包（写注册表 + Reload）。</summary>
    public void UnloadPackage(string packageId)
    {
        var result = _app.Assets.UnloadPackage(packageId);
        StatusMessage = result.Succeeded ? null : string.Join("\n", result.Issues.Select(i => i.Message));
        Refresh();
    }

    /// <summary>上移资产包（delta=-1）。</summary>
    public void MoveUp(string packageId)
    {
        var result = _app.Assets.MovePackage(packageId, -1);
        StatusMessage = result.Succeeded ? null : string.Join("\n", result.Issues.Select(i => i.Message));
        Refresh();
    }

    /// <summary>下移资产包（delta=+1）。</summary>
    public void MoveDown(string packageId)
    {
        var result = _app.Assets.MovePackage(packageId, +1);
        StatusMessage = result.Succeeded ? null : string.Join("\n", result.Issues.Select(i => i.Message));
        Refresh();
    }
}

/// <summary>版本项 DTO（UI 层）。</summary>
public sealed class AssetVersionItem
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public bool IsActive { get; init; }
}

/// <summary>资产包项 DTO（UI 层）。</summary>
public sealed class AssetPackageItem
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
}
