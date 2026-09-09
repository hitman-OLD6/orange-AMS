using System.Diagnostics;
using System.Text;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 外部 CLI 命令查找与执行（I-Q3 裁决 a：自实现 PATH 遍历 + 平台扩展名 + tsc 的 node_modules\.bin + 静态缓存）。
/// </summary>
public static class LintCliRunner
{
    private static readonly Dictionary<string, string?> s_executableCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object s_cacheLock = new();

    /// <summary>查找命令可执行文件完整路径。找不到返回 null（结果缓存，避免重复扫 PATH）。</summary>
    /// <param name="name">命令名（如 tsc/node/gcc）或含路径的完整文件名。</param>
    /// <param name="workspaceRoot">工作区根（tsc 的 node_modules\.bin 探测用，可空）。</param>
    public static string? FindExecutable(string name, string? workspaceRoot = null)
    {
        lock (s_cacheLock)
        {
            if (s_executableCache.TryGetValue(name, out var cached))
                return cached;
        }

        var found = FindExecutableCore(name, workspaceRoot);

        lock (s_cacheLock)
            s_executableCache[name] = found;
        return found;
    }

    private static string? FindExecutableCore(string name, string? workspaceRoot)
    {
        // 含路径分隔符 → 直接探测完整路径
        if (name.Contains(Path.DirectorySeparatorChar) || name.Contains(Path.AltDirectorySeparatorChar))
            return File.Exists(name) ? Path.GetFullPath(name) : null;

        var extensions = OperatingSystem.IsWindows()
            ? new[] { ".exe", ".cmd", ".bat", "" }
            : new[] { "" };

        // ① PATH 遍历
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.IsNullOrWhiteSpace(dir))
                continue;
            foreach (var ext in extensions)
            {
                var candidate = Path.Combine(dir.Trim(), name + ext);
                if (File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }
        }

        // ② tsc 特殊：项目本地 node_modules\.bin（tsc 常不在全局 PATH）
        if (name.Equals("tsc", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(workspaceRoot))
        {
            var binDir = Path.Combine(workspaceRoot, "node_modules", ".bin");
            foreach (var ext in extensions)
            {
                var candidate = Path.Combine(binDir, "tsc" + ext);
                if (File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    /// <summary>执行命令并捕获输出（UTF-8 输出编码）。返回 (exitCode, stdout, stderr, timedOut)。超时杀进程树。</summary>
    public static async Task<(int exitCode, string stdout, string stderr, bool timedOut)> RunAsync(
        string executable,
        string arguments,
        string workingDirectory,
        TimeSpan timeout,
        CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        var psi = new ProcessStartInfo
        {
            FileName = executable,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"无法启动进程: {executable}");

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cts.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(cts.Token);

        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            timedOut = true;
            try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
        }

        string stdout, stderr;
        try { stdout = await stdoutTask.ConfigureAwait(false); } catch { stdout = ""; }
        try { stderr = await stderrTask.ConfigureAwait(false); } catch { stderr = ""; }

        return (timedOut ? -1 : process.ExitCode, stdout ?? "", stderr ?? "", timedOut);
    }
}
