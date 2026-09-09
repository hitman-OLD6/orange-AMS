using System.Diagnostics;
using System.Text;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// Shell 执行工具集（shell 包，2026-08-09 工具包拆分）。
/// 执行系统命令。不持有状态，所有运行时信息从 ToolCallContext 获取。
/// </summary>
[ToolPackage("shell")]
public static class ShellTools
{
    [ToolFunction("执行系统命令。Windows 环境使用 cmd.exe（已自动设置 UTF-8 代码页），Linux 环境使用 bash。工作目录默认为 Workspace Root，无需手动 cd。建议优先使用跨平台命令（如 python -c）避免 Windows 命令兼容性问题。评估命令安全性后再调用。")]
    public static async Task<object> ExecuteShell(
        [ToolParameter("要执行的命令。工作目录已为 Workspace Root，文件路径用相对路径即可。Windows 注意：避免用 echo > 写文件（会误输出到 PRN 设备），改用 python -c；findstr 对部分路径模式匹配失败，建议用 python -c 替代")] string command,
        [ToolParameter("工作目录，可选，默认 Workspace Root")] string? workingDirectory = null,
        [ToolParameter("超时秒数，默认 60，最大 300")] int timeoutSeconds = ToolHelpers.DefaultShellTimeoutSec,
        ToolCallContext context = null!,
        CancellationToken ct = default)
    {
        var startTime = DateTime.UtcNow;
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var workDir = workingDirectory is not null
                ? Path.GetFullPath(workingDirectory)
                : workspaceRoot;

            if (timeoutSeconds < 1) timeoutSeconds = ToolHelpers.DefaultShellTimeoutSec;
            if (timeoutSeconds > ToolHelpers.MaxShellTimeoutSec) timeoutSeconds = ToolHelpers.MaxShellTimeoutSec;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            // Windows: 前置 chcp 65001 设置 UTF-8 代码页，避免 GBK/CLIXML 乱码
            var effectiveCommand = OperatingSystem.IsWindows()
                ? $"chcp 65001 > nul 2>&1 && {command}"
                : command;

            var psi = new ProcessStartInfo
            {
                FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/bash",
                Arguments = OperatingSystem.IsWindows() ? $"/c \"{effectiveCommand}\"" : $"-c \"{effectiveCommand}\"",
                WorkingDirectory = workDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };

            using var process = Process.Start(psi)
                ?? throw new InvalidOperationException("无法启动进程");

            // 从 BaseStream 读取原始字节，后续用 SmartDecode 智能解码
            // （不依赖 StandardOutputEncoding，避免 GBK 字节被强制按 UTF-8 解码导致乱码）
            var stdoutBytesTask = ToolHelpers.ReadAllBytesAsync(process.StandardOutput.BaseStream, cts.Token);
            var stderrBytesTask = ToolHelpers.ReadAllBytesAsync(process.StandardError.BaseStream, cts.Token);

            var timedOut = false;
            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                timedOut = true;
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
            }

            var stdoutBytes = await stdoutBytesTask;
            var stderrBytes = await stderrBytesTask;

            // 智能解码：UTF-8 优先，失败回退 OEM 代码页（GBK 等）
            var stdout = ToolHelpers.SmartDecode(stdoutBytes);
            var stderr = ToolHelpers.SmartDecode(stderrBytes);

            // 过滤 PowerShell CLIXML 乱码（Windows cmd.exe 调用 PowerShell 脚本时常见）
            stdout = ToolHelpers.FilterCliXml(stdout);
            stderr = ToolHelpers.FilterCliXml(stderr);

            var duration = DateTime.UtcNow - startTime;

            return new
            {
                command,
                workingDirectory = workDir,
                exitCode = timedOut ? -1 : process.ExitCode,
                stdout = ToolHelpers.TruncateString(stdout ?? "", ToolHelpers.MaxStdoutChars),
                stderr = ToolHelpers.TruncateString(stderr ?? "", ToolHelpers.MaxStderrChars),
                stdoutTruncated = (stdout?.Length ?? 0) > ToolHelpers.MaxStdoutChars,
                stderrTruncated = (stderr?.Length ?? 0) > ToolHelpers.MaxStderrChars,
                timedOut,
                durationMs = (long)duration.TotalMilliseconds
            };
        }
        catch (Exception ex)
        {
            // 进程启动失败等异常 → ToolResult.Error（G3）
            return ToolResult.Error(context.ToolCallId, $"执行命令失败: {ex.Message}");
        }
    }
}
