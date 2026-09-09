using System.Diagnostics;

using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Orange.Ams.UI.Views;

/// <summary>
/// 启动故障提示窗口——程序入口捕获致命异常后展示。
/// 通用故障：提示用户检查配置文件；AI 服务未配置：提示填写 apiKey 并打开 ai-services 目录。
/// </summary>
public partial class FatalErrorWindow : Window
{
    private readonly string? _configPath;
    private readonly string? _aiServicesDir;

    /// <summary>公共无参构造函数（Avalonia XAML 加载要求）。</summary>
    public FatalErrorWindow()
    {
        InitializeComponent();
    }

    /// <summary>通用启动故障窗口。</summary>
    public FatalErrorWindow(string title, string detail, string hint, string? configPath) : this()
    {
        _configPath = configPath;

        ErrorTitle.Text = title;
        ErrorDetail.Text = detail;
        HintText.Text = hint;
        ConfigPathText.Text = string.IsNullOrEmpty(configPath)
            ? "未定位到配置文件（默认从程序目录查找 orange-config.json）。"
            : $"配置文件: {configPath}";

        // 通用故障：隐藏"打开 ai-services 目录"按钮
        OpenDirButton.IsVisible = false;
    }

    /// <summary>AI 服务未配置窗口：非红色报错样式，引导填写 apiKey。</summary>
    public FatalErrorWindow(string header, string title, string hint, string configPath, string aiServicesDir) : this()
    {
        _configPath = configPath;
        _aiServicesDir = aiServicesDir;

        HeaderTitle.Text = header;
        Title = header;
        ErrorTitle.Text = title;
        HintText.Text = hint;
        ConfigPathText.Text = $"配置文件: {configPath}";

        // 提示样式（非红色故障）：标题用默认前景，详情边框用浅色中性背景
        ErrorTitle.Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#3A6EA5"));
        DetailBorder.Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#F0F4F8"));
        ErrorDetail.Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#2B3A4A"));
        ErrorDetail.Text = "尚未配置任何可用的 AI 服务。";

        // 隐藏"打开配置文件"（配置源是 ai-services 目录而非 orange-config.json 内节）
        OpenConfigButton.IsVisible = false;
    }

    /// <summary>打开 ai-services 目录（用系统文件管理器）供用户查看占位配置。</summary>
    private void OpenDirButton_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_aiServicesDir) || !Directory.Exists(_aiServicesDir))
            return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _aiServicesDir, UseShellExecute = true });
        }
        catch
        {
            // 打开失败则忽略，用户可手动打开
        }
    }

    /// <summary>打开配置文件（用系统默认程序）供用户修改。</summary>
    private void OpenConfigButton_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_configPath) || !File.Exists(_configPath))
            return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = _configPath, UseShellExecute = true });
        }
        catch
        {
            // 打开失败则忽略，用户可手动打开
        }
    }

    /// <summary>退出应用。</summary>
    private void ExitButton_Click(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
