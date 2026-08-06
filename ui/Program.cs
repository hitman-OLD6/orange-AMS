using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;

namespace Orange.Ams.UI;

internal class Program
{
    // Avalonia 配置：若需在未自定义时支持非默认主题/字体，取消注释以下行。
    // public static AppBuilder BuildAvaloniaApp() =>
    //     AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            return 0;
        }
        catch (Exception ex)
        {
            // 兜底捕获：App.OnFrameworkInitializationCompleted 已处理启动故障时通常不会走到这里。
            // 此处防止任何未预期异常导致进程静默崩溃，输出错误信息并返回非零退出码。
            Console.Error.WriteLine("[Orange.Ams.UI] 启动失败:");
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
