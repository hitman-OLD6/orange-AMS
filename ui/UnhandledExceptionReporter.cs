using System.IO;
using System.Threading;

using Avalonia.Threading;

using Orange.Ams.UI.Views;

namespace Orange.Ams.UI;

/// <summary>
/// 未处理异常报告器（独立子程序）：订阅三处全局未处理异常钩子，捕获后弹独立报错窗 + 落盘日志。
/// 三类异常弹窗策略不同：UI 线程异常非模态弹（已 Handled）；后台线程致命异常（AppDomain）阻塞弹；
/// 未观察 Task 异常（非致命）异步弹。
/// </summary>
public static class UnhandledExceptionReporter
{
    /// <summary>弹窗显示中标志：弹窗关闭（Closed）时才复位，避免非模态 Show 后立即复位导致重复弹窗。</summary>
    private static int _isShowing;

    /// <summary>最近弹窗的根本异常（ReferenceEquals 去重：同一根异常经 Dispatcher 与 TaskScheduler 双重报告时只弹一次）。</summary>
    private static Exception? _lastReportedRoot;

    /// <summary>后台线程致命异常（AppDomain.UnhandledException）处理器。进程即将终止（IsTerminating），须阻塞弹窗到用户关闭。</summary>
    public static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            Report(ex, blockUntilClosed: true);
    }

    /// <summary>未观察 Task 异常（TaskScheduler.UnobservedTaskException）处理器。非致命，不阻塞终结器线程。</summary>
    public static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Report(e.Exception, blockUntilClosed: false);
    }

    /// <summary>UI 线程异常（Dispatcher.UIThread.UnhandledException）处理器。</summary>
    public static void OnDispatcherUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // 关键：设 Handled=true 阻止 Avalonia 立即崩溃——否则异常在处理器返回后继续传播，
        // 弹窗会随进程崩溃一起消失（此前"闪退无报错"的根因）。进程退出改由弹窗"退出程序"按钮承担。
        e.Handled = true;
        Report(e.Exception, blockUntilClosed: false);
    }

    /// <summary>统一入口：先落盘日志（兜底），再按来源调度弹窗。</summary>
    private static void Report(Exception ex, bool blockUntilClosed)
    {
        WriteCrashLog(ex);

        var root = Unwrap(ex);

        // 去重 1：同一根本异常已弹过——Dispatcher 与 TaskScheduler 对同一异常的双重报告只弹一次
        if (ReferenceEquals(_lastReportedRoot, root))
            return;

        // 去重 2：弹窗显示中
        if (Interlocked.Exchange(ref _isShowing, 1) != 0)
            return;

        _lastReportedRoot = root;

        if (Dispatcher.UIThread.CheckAccess())
        {
            // UI 线程：直接非模态弹窗（Dispatcher.UnhandledException 场景已设 Handled）
            ShowWindow(ex, closed: null);
        }
        else if (blockUntilClosed)
        {
            // 后台线程 + 致命（AppDomain，进程即将终止）：Invoke 到 UI 线程弹窗，并阻塞后台线程直到用户关闭，
            // 否则弹窗会随进程终止一起消失（此前"静默崩溃"的根因）。
            try
            {
                using var closed = new ManualResetEventSlim(false);
                Dispatcher.UIThread.Invoke(() => ShowWindow(ex, closed));
                closed.Wait();
                Interlocked.Exchange(ref _isShowing, 0);
            }
            catch
            {
                // UI 线程不可用（dispatcher 已停止）等——日志已兜底
                Interlocked.Exchange(ref _isShowing, 0);
            }
        }
        else
        {
            // 后台线程 + 非致命（TaskScheduler）：Post 异步弹窗，不阻塞终结器线程
            Dispatcher.UIThread.Post(() => ShowWindow(ex, closed: null));
        }
    }

    /// <summary>弹独立报错窗（非模态 + 置顶）。<paramref name="closed"/> 非空时在窗口关闭后释放阻塞线程。</summary>
    private static void ShowWindow(Exception ex, ManualResetEventSlim? closed)
    {
        try
        {
            var window = new UnhandledExceptionWindow(ex) { Topmost = true };
            if (closed is not null)
                window.Closed += (_, _) => closed.Set();
            else
                window.Closed += (_, _) => Interlocked.Exchange(ref _isShowing, 0);
            window.Show();
        }
        catch
        {
            // 弹窗失败——报错已由 WriteCrashLog 落盘
            closed?.Set();
            Interlocked.Exchange(ref _isShowing, 0);
        }
    }

    /// <summary>把 AggregateException（TaskScheduler.UnobservedTaskException 报告形态）展开到根本异常，供去重与展示对齐。</summary>
    private static Exception Unwrap(Exception ex)
    {
        while (ex is AggregateException agg && agg.InnerExceptions.Count == 1)
            ex = agg.InnerExceptions[0];
        return ex;
    }

    /// <summary>崩溃日志落盘：写入程序目录 logs/ 下按时间戳命名的独立文件，供闪退后人工查看。</summary>
    private static void WriteCrashLog(Exception ex)
    {
        try
        {
            var logDir = Path.Combine(AppContext.BaseDirectory, "logs");
            Directory.CreateDirectory(logDir);
            var path = Path.Combine(logDir, $"crash-{DateTime.Now:yyyyMMdd-HHmmss-fff}.log");
            File.AppendAllText(path, ex + Environment.NewLine + Environment.NewLine);
        }
        catch
        {
            // 日志写入失败则放弃（无更可靠载体）
        }
    }
}
