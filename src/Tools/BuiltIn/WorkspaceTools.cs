using System.Text.Json;

using Orange.Ams.Modules;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 工作区信息与时间工具集（workspace 包，2026-08-09 工具包拆分）。
/// 获取工作区信息与当前时间。不持有状态，所有运行时信息从 ToolCallContext 获取。
/// </summary>
[ToolPackage("workspace")]
public static class WorkspaceTools
{
    [ToolFunction("获取当前 Workspace 信息：根目录绝对路径、操作系统、顶层文件列表（不含内部管理系统文件）、已打开窗口。")]
    public static object GetWorkspaceInfo(ToolCallContext context = null!)
    {
        var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
        var windows = context.Agent.GetModules<FileWindowModule>();
        var absRoot = Path.GetFullPath(workspaceRoot);
        var exists = Directory.Exists(absRoot);
        var isWindows = OperatingSystem.IsWindows();

        // 顶层目录列表（帮助 LLM 快速了解项目结构，避免重复 ListDirectory）
        string[]? topEntries = null;
        if (exists)
        {
            try
            {
                topEntries = Directory.GetFileSystemEntries(absRoot)
                    .Where(p => !ToolHelpers.IsInProtectedDirectory(p, absRoot))
                    .Where(p => !ToolHelpers.IsWorkspaceDocFile(absRoot, p))
                    .Select(p =>
                    {
                        var name = Path.GetFileName(p);
                        return Directory.Exists(p) ? name + "/" : name;
                    })
                    .ToArray();
            }
            catch { /* 权限不足等忽略 */ }
        }

        return new
        {
            workspaceRoot = absRoot.Replace('\\', '/'),
            exists,
            os = isWindows ? "windows" : "linux",
            shellHint = isWindows
                ? "Use Windows commands (dir, type, findstr). Working directory is already workspaceRoot."
                : "Use Linux commands (ls, cat, grep). Working directory is already workspaceRoot.",
            topEntries = topEntries ?? Array.Empty<string>(),
            openWindows = windows.Select(w => new
            {
                windowId = w.WindowId,
                filePath = Path.GetRelativePath(absRoot, w.FilePath).Replace('\\', '/'),
                startLine = w.StartLine,
                lineCount = w.LineCount,
                totalLines = w.TotalLines,
                encoding = w.Encoding,
                state = w.State.ToString().ToLowerInvariant()
            }).ToArray()
        };
    }

    [ToolFunction("获取指定时区的当前日期和时间")]
    public static ToolResult GetCurrentTime(
        [ToolParameter("IANA 格式时区名（如 Asia/Shanghai、America/New_York）")] string timezone = "UTC",
        ToolCallContext context = null!)
    {
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById(timezone);
            var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
            var result = JsonSerializer.Serialize(new
            {
                datetime = now.ToString("yyyy-MM-dd HH:mm:ss zzz"),
                timezone = timezone,
            });
            return ToolResult.Success(context.ToolCallId, result);
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"无法找到时区 '{timezone}': {ex.Message}");
        }
    }
}
