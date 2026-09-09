using Orange.Ams.Context;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// CONTEXT 文档工具集（context 包，2026-08-09 工具包拆分）。
/// 由 Role 白名单控制可见性：WriteContext / WriteContextMap / AppendContext / AppendContextMap / ReplaceInContext / ReplaceInContextMap。
/// 从旧 GrillFlowTools 拆出（CONTEXT 工具语义独立，被多个非 grill Role 引用）。
/// </summary>
[ToolPackage("context")]
public static class ContextTools
{
    /// <summary>CONTEXT 文件服务（无状态，静态单例）。</summary>
    private static readonly ContextFileService s_contextService = new();

    /// <summary>获取 CONTEXT 根路径（{workspaceRoot}/.ams/context/）。</summary>
    private static string GetContextRoot(ToolCallContext context)
    {
        if (context.Agent.Config is null)
            throw new InvalidOperationException("Agent.Config 为 null--agent 可能已被销毁");
        var workspaceRoot = context.Agent.Config.WorkspaceRoot;
        return Path.Combine(workspaceRoot, ".ams", "context");
    }

    /// <summary>
    /// 全写领域 CONTEXT.md。目录不存在时懒创建。
    /// </summary>
    [ToolFunction("全写领域 CONTEXT.md（覆盖已有内容）。目录不存在时自动创建。")]
    public static ToolResult WriteContext(
        [ToolParameter("领域目录名（不含路径分隔符，如 grill-mode）")] string dirName,
        [ToolParameter("CONTEXT.md 完整内容")] string content,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(dirName))
            return ToolResult.Error(context.ToolCallId, "缺少参数: dirName");
        if (string.IsNullOrWhiteSpace(content))
            return ToolResult.Error(context.ToolCallId, "缺少参数: content");

        var contextRoot = GetContextRoot(context);
        s_contextService.WriteContextMd(contextRoot, dirName, content);

        return ToolResult.Success(context.ToolCallId,
            $$"""{"written":true,"dir":"{{dirName}}"}""");
    }

    /// <summary>
    /// 全写 CONTEXT-MAP.md（覆盖已有内容）。仅 PlannerPlanningRole 可用。
    /// </summary>
    [ToolFunction("全写项目级 CONTEXT-MAP.md（覆盖已有内容）。仅项目规划者（PlannerPlanningRole）可用。")]
    public static ToolResult WriteContextMap(
        [ToolParameter("CONTEXT-MAP.md 完整内容")] string content,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(content))
            return ToolResult.Error(context.ToolCallId, "缺少参数: content");

        var contextRoot = GetContextRoot(context);
        s_contextService.WriteContextMap(contextRoot, content);

        return ToolResult.Success(context.ToolCallId,
            """{"written":true}""");
    }

    /// <summary>
    /// 追加内容到领域 CONTEXT.md 末尾。目录不存在时懒创建。
    /// </summary>
    [ToolFunction("追加内容到领域 CONTEXT.md 末尾。目录不存在时自动创建。")]
    public static ToolResult AppendContext(
        [ToolParameter("领域目录名")] string dirName,
        [ToolParameter("要追加的内容")] string content,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(dirName))
            return ToolResult.Error(context.ToolCallId, "缺少参数: dirName");
        if (string.IsNullOrWhiteSpace(content))
            return ToolResult.Error(context.ToolCallId, "缺少参数: content");

        var contextRoot = GetContextRoot(context);
        s_contextService.AppendContextMd(contextRoot, dirName, content);

        return ToolResult.Success(context.ToolCallId,
            $$"""{"appended":true,"dir":"{{dirName}}"}""");
    }

    /// <summary>
    /// 追加内容到 CONTEXT-MAP.md 末尾。
    /// </summary>
    [ToolFunction("追加内容到项目级 CONTEXT-MAP.md 末尾。")]
    public static ToolResult AppendContextMap(
        [ToolParameter("要追加的内容")] string content,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(content))
            return ToolResult.Error(context.ToolCallId, "缺少参数: content");

        try
        {
            var contextRoot = GetContextRoot(context);
            s_contextService.AppendContextMap(contextRoot, content);
            var filePath = Path.Combine(contextRoot, "CONTEXT-MAP.md");

            return ToolResult.Success(context.ToolCallId,
                $$"""{"appended":true,"path":"{{filePath.Replace("\\", "\\\\")}}"}""");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId,
                $"AppendContextMap 失败: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// 补丁替换领域 CONTEXT.md 中的文本。oldText 必须唯一匹配。
    /// </summary>
    [ToolFunction("补丁替换领域 CONTEXT.md 中的文本。oldText 必须唯一匹配。")]
    public static ToolResult ReplaceInContext(
        [ToolParameter("领域目录名")] string dirName,
        [ToolParameter("被替换的旧文本（必须唯一匹配）")] string oldText,
        [ToolParameter("替换后的新文本")] string newText,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(dirName))
            return ToolResult.Error(context.ToolCallId, "缺少参数: dirName");
        if (string.IsNullOrWhiteSpace(oldText))
            return ToolResult.Error(context.ToolCallId, "缺少参数: oldText");

        var contextRoot = GetContextRoot(context);
        var (success, error) = s_contextService.ReplaceInContextMd(contextRoot, dirName, oldText, newText);
        if (!success)
            return ToolResult.Error(context.ToolCallId, error ?? "替换失败");

        return ToolResult.Success(context.ToolCallId,
            $$"""{"replaced":true,"dir":"{{dirName}}"}""");
    }

    /// <summary>
    /// 补丁替换 CONTEXT-MAP.md 中的文本。oldText 必须唯一匹配。
    /// </summary>
    [ToolFunction("补丁替换项目级 CONTEXT-MAP.md 中的文本。oldText 必须唯一匹配。")]
    public static ToolResult ReplaceInContextMap(
        [ToolParameter("被替换的旧文本（必须唯一匹配）")] string oldText,
        [ToolParameter("替换后的新文本")] string newText,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(oldText))
            return ToolResult.Error(context.ToolCallId, "缺少参数: oldText");

        var contextRoot = GetContextRoot(context);
        var (success, error) = s_contextService.ReplaceInContextMap(contextRoot, oldText, newText);
        if (!success)
            return ToolResult.Error(context.ToolCallId, error ?? "替换失败");

        return ToolResult.Success(context.ToolCallId,
            """{"replaced":true}""");
    }
}
