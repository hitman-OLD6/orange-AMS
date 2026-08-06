using Orange.Ams.Modules;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 文件历史工具集——静态类，提供文件操作的列出、撤销与委托级撤销工具。
/// 经 ToolReflectionScanner.ScanType 注册。可见性由 FileHistoryModule 门控
/// （有操作记录时可见 UndoFileChange/ListFileOperations；有活跃委托时叠加 UndoDelegation）。
/// 工具内错误 catch 后返回 ToolResult.Error（不抛异常）。
/// </summary>
[ToolPackage("ams")]
public static class FileHistoryTools
{
    // ═══════════════════════════════════════════
    //  文件历史工具（3 个）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 撤销文件最近一次修改（单文件撤销）。仅允许撤销当前 agent 自己产生的操作；
    /// 逆操作将恢复磁盘内容并置入 redo 栈（供后续重放）。
    /// </summary>
    [ToolFunction("撤销指定文件的最近一次修改，恢复到修改前的状态。仅允许撤销当前 agent 自己产生的操作（委托产生的操作请用 UndoDelegation）。")]
    public static object UndoFileChange(
        [ToolParameter("文件路径，撤销该文件最近一次修改")] string filePath,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModule<FileHistoryModule>();
            if (module is null)
                return ToolResult.Error(context.ToolCallId, "文件历史模块未启用");

            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolvedPath = Path.IsPathRooted(filePath)
                ? Path.GetFullPath(filePath)
                : Path.GetFullPath(Path.Combine(workspaceRoot, filePath));

            var (restoredPath, errorMessage) = module.UndoFile(resolvedPath, context.Agent.Id.ToString("N"));

            if (errorMessage is not null)
                return ToolResult.Error(context.ToolCallId, errorMessage);

            var relativePath = Path.GetRelativePath(workspaceRoot, restoredPath!).Replace('\\', '/');

            return new
            {
                success = true,
                message = $"已撤销: {relativePath}",
                restoredFilePath = relativePath,
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"撤销文件修改失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 列出文件操作记录。无参数时列出全部文件的操作（最新在前），指定 filePath 时仅列出该文件的操作。
    /// 摘要包含操作类型/agent/委托/时间/来源工具/可读描述/可撤销性，不含内容。
    /// </summary>
    [ToolFunction("列出文件操作记录。每次文件修改（WriteFile/ReplaceInFile/DeleteFile）都会被记录。无参数时列出全部，指定 filePath 时仅列出该文件的记录。")]
    public static object ListFileOperations(
        [ToolParameter("文件路径，可选，仅列出该文件的操作记录")] string? filePath = null,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModule<FileHistoryModule>();
            if (module is null)
                return ToolResult.Error(context.ToolCallId, "文件历史模块未启用");

            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;

            // filePath 解析为绝对路径（若提供）
            string? resolvedPath = null;
            if (!string.IsNullOrEmpty(filePath))
            {
                resolvedPath = Path.IsPathRooted(filePath)
                    ? Path.GetFullPath(filePath)
                    : Path.GetFullPath(Path.Combine(workspaceRoot, filePath));
            }

            var operations = module.ListOperations(resolvedPath);

            return new
            {
                totalCount = operations.Count,
                operations = operations.Select(o => new
                {
                    filePath = Path.GetRelativePath(workspaceRoot, o.FilePath).Replace('\\', '/'),
                    type = o.Summary.Type,
                    agentId = o.Summary.AgentId,
                    delegationId = o.Summary.DelegationId,
                    timestamp = o.Summary.Timestamp.ToString("O"),
                    toolName = o.Summary.ToolName,
                    description = o.Summary.Description,
                    canUndo = o.Summary.CanUndo,
                    canUndoReason = o.Summary.CanUndoReason,
                }).ToArray(),
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"列出文件操作失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 委托级批量撤销：撤销指定委托（DelegationId）产生的全部文件操作。
    /// recursive=true 时沿活跃委托树递归撤销该委托及其全部子孙委托的操作。
    /// 仅委托的父 agent（或委托子树所有者）可执行；无权限时返回错误。
    /// </summary>
    [ToolFunction("撤销指定委托产生的全部文件操作（跨文件批量）。仅委托的父 agent 可执行，权限校验失败时返回错误。recursive=true 时递归撤销该委托及其全部子孙委托产生的操作。")]
    public static object UndoDelegation(
        [ToolParameter("委托 ID（DelegationId）")] string delegationId,
        [ToolParameter("是否递归撤销该委托及其全部子孙委托产生的操作（默认 false，仅该委托自身）")] bool recursive = false,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModule<FileHistoryModule>();
            if (module is null)
                return ToolResult.Error(context.ToolCallId, "文件历史模块未启用");

            var (undoneCount, messages) = module.UndoDelegation(delegationId, context.Agent, recursive);

            if (undoneCount == 0 && messages.Any(m => m.StartsWith("无权限", StringComparison.Ordinal)))
                return ToolResult.Error(context.ToolCallId, messages.First(m => m.StartsWith("无权限", StringComparison.Ordinal)));

            return new
            {
                success = true,
                undoneCount,
                messages = messages.ToArray(),
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"委托级撤销失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 批量撤销：按路径前缀（pathPrefix）与/或时间起点（from）筛选，按全局 LIFO 连续撤销。
    /// 授权受撤销作用域约束（自身委托子树递归到底层）；越权操作挡路即停止对应文件，不误撤。
    /// </summary>
    [ToolFunction("批量撤销文件操作。可选 pathPrefix（目录前缀，撤销该目录树内文件的全部现存操作）与 from（ISO 8601 时间，撤销该时间点及之后的操作、回到该时刻状态），可单独或组合。仅能撤销当前 agent 及其委托子树（递归到底层）产生的操作，作用域外操作会停止对应文件。")]
    public static object BatchUndo(
        [ToolParameter("目录前缀（可选），撤销该路径及其子目录内文件的全部现存操作")] string? pathPrefix = null,
        [ToolParameter("时间起点（可选，ISO 8601），撤销该时间点及之后的所有操作")] string? from = null,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModule<FileHistoryModule>();
            if (module is null)
                return ToolResult.Error(context.ToolCallId, "文件历史模块未启用");

            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;

            // pathPrefix 解析为绝对路径前缀（若提供）
            string? resolvedPrefix = null;
            if (!string.IsNullOrEmpty(pathPrefix))
            {
                resolvedPrefix = Path.IsPathRooted(pathPrefix)
                    ? Path.GetFullPath(pathPrefix)
                    : Path.GetFullPath(Path.Combine(workspaceRoot, pathPrefix));
            }

            // from 解析为 UTC（若提供，含边界）
            DateTime? fromUtc = null;
            if (!string.IsNullOrEmpty(from))
            {
                if (!DateTime.TryParse(from, null,
                        System.Globalization.DateTimeStyles.AdjustToUniversal
                        | System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed))
                    return ToolResult.Error(context.ToolCallId, "from 参数格式无效，应为 ISO 8601 时间");
                fromUtc = parsed;
            }

            var (undoneCount, messages) = module.RunBatchUndo(context.Agent, resolvedPrefix, fromUtc, null);

            return new
            {
                success = true,
                undoneCount,
                messages = messages.ToArray(),
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"批量撤销失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 撤销全局最近 N 条文件操作（按时间倒序）。授权受撤销作用域约束；作用域外操作停止对应文件。
    /// </summary>
    [ToolFunction("撤销全局最近 N 条文件操作（按时间倒序）。仅撤销当前 agent 及其委托子树（递归到底层）产生的操作，作用域外操作会停止对应文件。")]
    public static object UndoLast(
        [ToolParameter("撤销条数（大于 0）")] int count,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModule<FileHistoryModule>();
            if (module is null)
                return ToolResult.Error(context.ToolCallId, "文件历史模块未启用");

            var (undoneCount, messages) = module.RunBatchUndo(context.Agent, null, null, count);

            return new
            {
                success = true,
                undoneCount,
                messages = messages.ToArray(),
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"撤销最近操作失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 重做指定文件的最近一次撤销（恢复撤销前的状态）。授权受撤销作用域约束。
    /// </summary>
    [ToolFunction("重做指定文件的最近一次撤销（恢复撤销前的状态）。仅能重做当前 agent 及其委托子树（递归到底层）产生的操作。")]
    public static object RedoFileChange(
        [ToolParameter("文件路径，重做该文件最近一次撤销")] string filePath,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModule<FileHistoryModule>();
            if (module is null)
                return ToolResult.Error(context.ToolCallId, "文件历史模块未启用");

            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var resolvedPath = Path.IsPathRooted(filePath)
                ? Path.GetFullPath(filePath)
                : Path.GetFullPath(Path.Combine(workspaceRoot, filePath));

            var (restoredPath, errorMessage) = module.RedoFile(resolvedPath, context.Agent);

            if (errorMessage is not null)
                return ToolResult.Error(context.ToolCallId, errorMessage);

            var relativePath = Path.GetRelativePath(workspaceRoot, restoredPath!).Replace('\\', '/');

            return new
            {
                success = true,
                message = $"已重做: {relativePath}",
                restoredFilePath = relativePath,
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"重做文件修改失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 全局重做最近 N 条文件操作（按时间倒序，与 UndoLast 对称）。授权受撤销作用域约束。
    /// </summary>
    [ToolFunction("全局重做最近 N 条文件操作（按时间倒序，与 UndoLast 对称）。仅能重做当前 agent 及其委托子树（递归到底层）产生的操作。")]
    public static object RedoLast(
        [ToolParameter("重做条数（大于 0）")] int count,
        ToolCallContext context = null!)
    {
        try
        {
            var module = context.Agent.GetModule<FileHistoryModule>();
            if (module is null)
                return ToolResult.Error(context.ToolCallId, "文件历史模块未启用");

            var (redoneCount, messages) = module.RedoLast(count, context.Agent);

            return new
            {
                success = true,
                redoneCount,
                messages = messages.ToArray(),
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"全局重做失败: {ex.Message}");
        }
    }
}
