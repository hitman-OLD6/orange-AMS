using System.Text.Json.Nodes;

using Avalonia;
using Avalonia.Controls;

using Orange.Ams.App;
using Orange.Ams.Config;
using Orange.Ams.UI.Editing;

namespace Orange.Ams.UI.Views;

/// <summary>
/// 配置文件编辑子窗口——读框架级 orange-config.json → 复用 GenericEditStrategy 表单推断，
/// 保存写回文件后触发配置重载（仅主界面打开）。
/// </summary>
public partial class ConfigEditWindow : Window
{
    private readonly OrangeApp _app;
    private readonly Action<string> _notify;

    /// <summary>无参构造（仅供 Avalonia XAML 运行时 loader 识别；实际使用参数化构造）。</summary>
    public ConfigEditWindow()
    {
        InitializeComponent();
        _app = null!;
        _notify = _ => { };
    }

    public ConfigEditWindow(OrangeApp app, Action<string> notify)
    {
        _app = app;
        _notify = notify;
        InitializeComponent();
        LoadConfig();
    }

    /// <summary>读配置文件 → 生成表单推断编辑面板。</summary>
    private void LoadConfig()
    {
        var path = GlobalConfigManager.ConfigFilePath;
        if (string.IsNullOrEmpty(path))
        {
            EditorHost.Content = new TextBlock { Text = "未找到配置文件。", Margin = new Thickness(0, 8) };
            return;
        }

        var snapshot = ConfigJsonIO.LoadFile(path);
        if (snapshot is null)
        {
            EditorHost.Content = new TextBlock { Text = "配置文件解析失败。", Margin = new Thickness(0, 8) };
            return;
        }

        EditorHost.Content = GenericEditStrategy.Instance.CreateEditPanel(snapshot, OnApply);
    }

    /// <summary>保存/取消回调：保存写回文件 → 配置重载 → 通知 → 关窗。</summary>
    private void OnApply(JsonObject? modified)
    {
        if (modified is null)
        {
            Close(); // 取消
            return;
        }

        var path = GlobalConfigManager.ConfigFilePath;
        if (string.IsNullOrEmpty(path))
        {
            _notify("配置保存失败：未找到配置文件路径。");
            Close();
            return;
        }

        try
        {
            ConfigJsonIO.SaveFile(path, modified);
            _app.ReloadConfig();
            _notify("配置已保存并重新加载。");
        }
        catch (Exception ex)
        {
            _notify($"配置保存/重载失败：{ex.Message}");
        }
        Close();
    }
}
