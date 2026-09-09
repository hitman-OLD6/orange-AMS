using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

// 设置 per-monitor DPI 感知 -- 必须在一切 GDI/窗口操作之前调用。
// 否则 GetClientRect/ClientToScreen 返回逻辑像素，CopyFromScreen 按物理像素截图，
// 导致截图位置偏移、尺寸不足。
try
{
    // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4
    SetProcessDpiAwarenessContext(new IntPtr(-4));
}
catch
{
    // 降级到 System DPI Aware
    try { SetProcessDPIAware(); } catch { }
}

try
{
    var builder = Host.CreateApplicationBuilder(args);

    // MCP stdio 协议使用 stdout 传输 JSON-RPC，必须清除所有 console logging
    // 否则日志输出会污染协议导致客户端断连（ObjectDisposedException）
    builder.Logging.ClearProviders();

    builder.Services.AddMcpServer()
        .WithStdioServerTransport()
        .WithToolsFromAssembly();

    await builder.Build().RunAsync();
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[ScreenOpsServer] Fatal: {ex}");
    Environment.Exit(1);
}

[DllImport("user32.dll")]
static extern bool SetProcessDpiAwarenessContext(IntPtr value);

[DllImport("user32.dll")]
static extern bool SetProcessDPIAware();
