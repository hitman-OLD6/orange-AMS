using System.Runtime.InteropServices;

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Orange.Ams.AiService;
using Orange.Ams.App;
using Orange.Ams.Config;
using Orange.Ams.UI.ViewModels;
using Orange.Ams.UI.Views;

namespace Orange.Ams.UI;

public class App : Application
{
    /// <summary>剪贴板持久化（关闭路径）：将本进程放在剪贴板上的 OLE 数据对象渲染到系统剪贴板，
    /// 使源进程退出后内容仍可粘贴。同步调用，无异步等待死锁风险（FlushAsync 内部 Task.Delay 依赖 UI 上下文续延）。</summary>
    [DllImport("ole32.dll")]
    private static extern int OleFlushClipboard();

    /// <summary>关闭前 flush 剪贴板（剪贴板持久化）。失败静默：无本进程剪贴板数据/剪贴板被占用时不阻塞退出。</summary>
    private static void FlushClipboardIfAvailable()
    {
        try
        {
            OleFlushClipboard();
        }
        catch
        {
            // flush 失败静默（不阻塞退出）
        }
    }
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // 未处理异常报告：UI 线程钩子（依赖 Avalonia Dispatcher，须在框架初始化完成后注册）。
        Dispatcher.UIThread.UnhandledException += UnhandledExceptionReporter.OnDispatcherUnhandledException;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            try
            {
                var viewModel = new MainWindowViewModel();
                var app = new OrangeApp();
                app.Initialize();

                var mainWindow = new MainWindow { DataContext = viewModel };
                viewModel.Initialize(app);

                // P5-UI-4：首次生成内置版本后无需重启——引导用户在"资产"菜单重新加载即可完全生效
                if (app.NeedsRestartForVersion)
                    viewModel.HomeStatusMessage = "首次启动已生成内置版本，请在「资产」菜单中点击「重新加载资产」，加载后业务工具将完全生效。";
                // M-14：启动时版本冲突（激活版本与框架/上次加载版本不兼容）不再静默——明确提示需重启
                else if (app.Assets.NeedsRestart)
                    viewModel.HomeStatusMessage = "资产版本冲突，需重启后重新加载。请重启应用。";

                desktop.MainWindow = mainWindow;
                desktop.ShutdownRequested += (_, _) =>
                {
                    // 剪贴板持久化：关闭前 flush 本进程剪贴板数据（覆盖内置 Ctrl+C 等非自控复制路径）
                    FlushClipboardIfAvailable();
                    viewModel.Shutdown();
                };
            }
            catch (AiServicesNotConfiguredException)
            {
                // AI 服务未配置（预期状态，非故障）：专门提示窗引导填写 apiKey，不显示红色报错
                ShowAiServicesNotConfigured(desktop);
                return;
            }
            catch (Exception ex)
            {
                // 启动失败（常见为配置的根目录故障）：弹窗报错并提示设定正确的值，不再进入主窗口
                ShowStartupFatalError(desktop, ex);
                return;
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// AI 服务未配置提示：引导用户到 ai-services 目录填写占位配置的 apiKey 后重启。
    /// 关闭窗口时退出应用。
    /// </summary>
    private static void ShowAiServicesNotConfigured(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var configPath = GlobalConfigManager.ConfigFilePath
            ?? Orange.Ams.App.Environment.LocateConfigFile()
            ?? "orange-config.json（默认从程序目录查找）";

        // 与 Initialize 一致的 AMS 根目录定位逻辑 → ai-services 目录
        var configSection = GlobalConfigManager.GetSection(OrangeAppConfig.ConfigModuleTypeId);
        var amsRootConfig = configSection?.TryGetPropertyValue("amsRootDirectory", out var amsRootNode) == true
            ? amsRootNode?.GetValue<string>()
            : null;
        var amsRoot = Orange.Ams.App.Environment.LocateAmsRoot(amsRootConfig);
        var aiServicesDir = Path.Combine(amsRoot, Orange.Ams.App.Environment.DefaultAiServicesDirName);

        var window = new FatalErrorWindow(
            header: "AI 服务未配置",
            title: "尚未配置任何可用的 AI 服务。",
            hint: "已自动生成占位配置文件（ai-services 目录下的 *.example.json）。\n\n" +
                  "请打开 ai-services 目录，在每个示例文件中填入你的 apiKey（其余字段已预填端点等默认值），" +
                  "保存后重新启动应用。",
            configPath: configPath,
            aiServicesDir: aiServicesDir);
        desktop.MainWindow = window;
        window.Closed += (_, _) => desktop.Shutdown();
        window.Show();
    }

    /// <summary>
    /// 启动失败处理：展示错误窗口说明故障原因，并提示用户检查配置（workspaceRoot / archiveStorePath 等），
    /// 设定正确的值后重新启动。窗口关闭时退出应用。
    /// </summary>
    private static void ShowStartupFatalError(IClassicDesktopStyleApplicationLifetime desktop, Exception ex)
    {
        var (isRootFault, detail, hint) = DescribeRootDirectoryFault(ex);

        var title = isRootFault
            ? "配置的根目录不可用"
            : "启动失败";

        var configPath = GlobalConfigManager.ConfigFilePath
            ?? Orange.Ams.App.Environment.LocateConfigFile()
            ?? "orange-config.json（默认从程序目录查找）";

        var window = new FatalErrorWindow(title, detail, hint, configPath);
        desktop.MainWindow = window;
        window.Closed += (_, _) => desktop.Shutdown();
        window.Show();
    }

    /// <summary>
    /// 判定异常是否属于"配置的根目录故障"并生成可读的错误详情与修复提示。
    /// 根目录故障 = 目录不存在/无权限/驱动器不可用等路径类 IO 异常。
    /// </summary>
    private static (bool IsRootFault, string Detail, string Hint) DescribeRootDirectoryFault(Exception ex)
    {
        // 取最内层的路径类异常作为故障根因
        var rootEx = ex;
        while (rootEx.InnerException is not null
               && rootEx is not DirectoryNotFoundException
               && rootEx is not UnauthorizedAccessException
               && rootEx is not IOException)
        {
            rootEx = rootEx.InnerException;
        }

        var isRootFault = rootEx is DirectoryNotFoundException
                          || rootEx is UnauthorizedAccessException
                          || rootEx is IOException
                          || rootEx is NotSupportedException;

        if (!isRootFault)
        {
            return (false, ex.ToString(),
                "发生未知启动错误。请查看详细信息，修复后重新启动。");
        }

        // 从异常消息中提取不可用路径（形如 "Could not find a part of the path 'x:\xxx'")
        var detail = rootEx.Message;
        var failedPath = ExtractPathFromMessage(rootEx.Message);

        var hint = failedPath is not null
            ? $"系统无法访问路径: {failedPath}。\n\n" +
              "请确认该磁盘/目录存在且可读写，然后在配置文件的 ConfigModule 节中设置正确的 workspaceRoot" +
              "（或 archiveStorePath），保存后重新启动。"
            : "配置的根目录不可访问（目录不存在、无权限或磁盘不可用）。\n\n" +
              "请确认磁盘/目录存在且可读写，然后在配置文件的 ConfigModule 节中设置正确的 workspaceRoot" +
              "（或 archiveStorePath），保存后重新启动。";

        return (true, detail, hint);
    }

    /// <summary>从异常消息中提取单引号包裹的失败路径（DirectoryNotFoundException 等路径类异常格式）。</summary>
    private static string? ExtractPathFromMessage(string message)
    {
        var start = message.IndexOf('\'');
        if (start < 0) return null;
        var end = message.IndexOf('\'', start + 1);
        if (end <= start + 1) return null;
        return message.Substring(start + 1, end - start - 1);
    }
}
