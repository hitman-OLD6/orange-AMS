using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace Orange.Ams.UI.Views;

/// <summary>
/// 未处理异常报错弹窗（独立组件，不复用 FatalErrorWindow）：
/// 展示异常类型/消息/完整堆栈三段 + "复制报错"（剪贴板持久化）+ "确定"（关闭后进程崩溃）。
/// </summary>
public partial class UnhandledExceptionWindow : Window
{
    private string _reportText = "";

    /// <summary>公共无参构造函数（Avalonia XAML 加载要求）。</summary>
    public UnhandledExceptionWindow()
    {
        InitializeComponent();
    }

    public UnhandledExceptionWindow(Exception ex) : this()
    {
        _reportText = ex.ToString();
        ExceptionTypeText.Text = ex.GetType().FullName ?? ex.GetType().Name;
        ExceptionMessageText.Text = ex.Message;
        StackTraceText.Text = _reportText;
    }

    /// <summary>"复制报错"：报错全文写入剪贴板并 flush（剪贴板持久化，源进程退出后仍可粘贴）。</summary>
    private async void CopyButton_Click(object? sender, RoutedEventArgs e)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null && !string.IsNullOrEmpty(_reportText))
        {
            await clipboard.SetTextAsync(_reportText);
            await clipboard.FlushAsync();
        }
    }

    /// <summary>"退出程序"：用户看完报错后终止进程（等价"闪退"——因 UI 线程异常已设 Handled 阻止崩溃，退出改由本按钮承担）。</summary>
    private void OkButton_Click(object? sender, RoutedEventArgs e)
    {
        Environment.Exit(1);
    }
}
