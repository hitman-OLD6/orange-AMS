using System.Text.Json;

using Orange.Ams.Assets;
using Orange.Ams.Tools;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 反思工具集——提示词优化闭环的工具（引擎机制必需，无条件注册，可见性由 ReflectorRole 白名单控制）。
/// 片段编辑工具（文件窗口式）：OpenPromptFragment（打开即生成草稿）/ ReplaceInPromptFragment /
/// RewritePromptFragment / CommitPromptDraft（提交为新版本）。
/// 反思流程工具：StartReflection（从归档生成反思 agent，经 ReflectionRuntime 转发宿主）/
/// FinishReflection（反思者表达"结束优化"，经 ReflectionRuntime 转发宿主销毁反思 agent）。
/// </summary>
[ToolPackage("reflection")]
public static class ReflectionTools
{
    // ═══════════════════════════════════════════
    //  片段编辑工具（文件窗口式）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 打开提示词片段（按 fragmentId），打开时自动生成内存草稿（草稿 = 当前生效内容）。
    /// 创建片段编辑窗口模块（注入草稿到上下文 + 贡献编辑工具可见性）。
    /// 嵌入式兜底片段（editable=false）拒绝打开。
    /// </summary>
    [ToolFunction("打开提示词片段（按片段 ID）。打开时自动生成内存草稿（草稿 = 当前生效内容），创建编辑窗口。嵌入式兜底片段不可打开。")]
    public static ToolResult OpenPromptFragment(
        [ToolParameter("提示词片段 ID（如 AdapterRole、CodeImplementation）")] string fragmentId,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(fragmentId))
            return ToolResult.Error(context.ToolCallId, "缺少参数: fragmentId");

        try
        {
            var info = PromptFragmentManager.Instance.GetInfo(fragmentId);
            if (info is null)
                return ToolResult.Error(context.ToolCallId, $"片段 '{fragmentId}' 不存在（未注册且无兜底）");

            if (!info.Editable)
                return ToolResult.Error(context.ToolCallId, $"片段 '{fragmentId}' 为内置兜底片段，不可编辑");

            if (context.Agent.GetModules<PromptFragmentWindowModule>().Any(m => m.FragmentId == fragmentId))
                return ToolResult.Error(context.ToolCallId, $"片段 '{fragmentId}' 已打开编辑窗口，请先提交或复用现有窗口");

            // 打开时生成草稿（草稿 = 当前生效文本；GetText 草稿优先，幂等初始化）
            var current = PromptFragmentManager.Instance.GetText(fragmentId) ?? "";
            PromptFragmentManager.Instance.WriteDraft(fragmentId, current);

            var module = new PromptFragmentWindowModule(fragmentId, current, info);
            module.Register(context.Agent);
            context.Agent.ContextManager!.RegisterContributor(module);

            var result = new
            {
                success = true,
                fragmentId,
                version = info.Version,
                path = info.FilePath ?? "",
                editable = info.Editable,
                message = $"片段 '{fragmentId}' 已打开（版本 {info.Version}），草稿已生成。可用 ReplaceInPromptFragment / RewritePromptFragment 编辑，完成后 CommitPromptDraft 提交为新版本。",
            };
            return ToolResult.Success(context.ToolCallId, JsonSerializer.Serialize(result));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"打开片段失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 补丁替换当前草稿中的文本。oldText 必须唯一匹配。
    /// </summary>
    [ToolFunction("补丁替换片段草稿中的文本（oldText 必须唯一匹配）。替换的是内存草稿，未提交。")]
    public static ToolResult ReplaceInPromptFragment(
        [ToolParameter("提示词片段 ID")] string fragmentId,
        [ToolParameter("被替换的旧文本（必须唯一匹配）")] string oldText,
        [ToolParameter("替换后的新文本")] string newText,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(fragmentId))
            return ToolResult.Error(context.ToolCallId, "缺少参数: fragmentId");
        if (string.IsNullOrWhiteSpace(oldText))
            return ToolResult.Error(context.ToolCallId, "缺少参数: oldText");

        try
        {
            var module = context.Agent.GetModules<PromptFragmentWindowModule>()
                .FirstOrDefault(m => m.FragmentId == fragmentId);
            if (module is null)
                return ToolResult.Error(context.ToolCallId, $"片段 '{fragmentId}' 未打开编辑窗口，请先 OpenPromptFragment");

            var current = PromptFragmentManager.Instance.GetText(fragmentId) ?? "";
            var count = CountOccurrences(current, oldText);
            if (count == 0)
                return ToolResult.Error(context.ToolCallId, "oldText 在草稿中不存在，请检查文本");
            if (count > 1)
                return ToolResult.Error(context.ToolCallId, $"oldText 在草稿中出现 {count} 次，不唯一。请提供更多上下文使匹配唯一");

            var updated = current.Replace(oldText, newText);
            PromptFragmentManager.Instance.WriteDraft(fragmentId, updated);
            module.UpdateContent(updated);

            return ToolResult.Success(context.ToolCallId,
                JsonSerializer.Serialize(new { replaced = true, fragmentId }));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"替换失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 重写片段草稿（整体替换当前草稿内容）。
    /// </summary>
    [ToolFunction("重写片段草稿（整体替换草稿内容）。写入的是内存草稿，未提交。")]
    public static ToolResult RewritePromptFragment(
        [ToolParameter("提示词片段 ID")] string fragmentId,
        [ToolParameter("新的完整片段内容")] string content,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(fragmentId))
            return ToolResult.Error(context.ToolCallId, "缺少参数: fragmentId");
        if (string.IsNullOrWhiteSpace(content))
            return ToolResult.Error(context.ToolCallId, "缺少参数: content");

        try
        {
            var module = context.Agent.GetModules<PromptFragmentWindowModule>()
                .FirstOrDefault(m => m.FragmentId == fragmentId);
            if (module is null)
                return ToolResult.Error(context.ToolCallId, $"片段 '{fragmentId}' 未打开编辑窗口，请先 OpenPromptFragment");

            PromptFragmentManager.Instance.WriteDraft(fragmentId, content);
            module.UpdateContent(content);

            return ToolResult.Success(context.ToolCallId,
                JsonSerializer.Serialize(new { rewritten = true, fragmentId }));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"重写失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 提交草稿为新版本（定稿：草稿 → 正式版本链，X3 递增，写盘）。
    /// 成功后移除编辑窗口模块（编辑工具不再可见）。提交后默认使用最新版本。
    /// </summary>
    [ToolFunction("提交片段草稿为新版本（定稿：草稿→正式版本链，版本号自动递增，写盘）。提交后该片段默认使用最新版本。")]
    public static ToolResult CommitPromptDraft(
        [ToolParameter("提示词片段 ID")] string fragmentId,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(fragmentId))
            return ToolResult.Error(context.ToolCallId, "缺少参数: fragmentId");

        try
        {
            if (!PromptFragmentManager.Instance.CommitDraft(fragmentId))
                return ToolResult.Error(context.ToolCallId, $"提交失败：片段 '{fragmentId}' 无草稿或无来源目录（定稿需磁盘片段文件）");

            // 移除编辑窗口模块（两处注销）
            foreach (var module in context.Agent.GetModules<PromptFragmentWindowModule>()
                         .Where(m => m.FragmentId == fragmentId).ToList())
            {
                context.Agent.ContextManager!.UnregisterContributor(module);
                context.Agent.RemoveModule(module);
            }

            var info = PromptFragmentManager.Instance.GetInfo(fragmentId);
            return ToolResult.Success(context.ToolCallId,
                JsonSerializer.Serialize(new
                {
                    committed = true,
                    fragmentId,
                    version = info?.Version ?? "?",
                    message = $"片段 '{fragmentId}' 已提交为新版本 {info?.Version ?? "?"}，后续构建默认使用最新版本。",
                }));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"提交失败: {ex.Message}");
        }
    }

    // ═══════════════════════════════════════════
    //  反思流程工具（经 ReflectionRuntime 转发宿主）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 发起反思——从指定任务归档生成反思 agent（保留任务上下文 + 最新资产 + ReflectorRole + 反思模式）。
    /// 可提供问题提示文本（questionPrompt）帮助反思者聚焦本次反思的主要问题/目标。
    /// 经 ReflectionRuntime.StartRequested 转发宿主生成并启动反思 agent。
    /// </summary>
    [ToolFunction("从任务归档发起反思：生成反思 agent（保留任务上下文，使用最新提示词资产，开启反思模式），审视并优化提示词片段。可提供问题提示文本（questionPrompt）帮助反思者聚焦本次反思的主要问题/目标（可选）。")]
    public static ToolResult StartReflection(
        [ToolParameter("任务归档 ID（如 {agentId}#{version}）")] string archiveId,
        [ToolParameter("问题提示文本（可选）：本次反思聚焦的主要问题或目标，可包含 skill 生成/优化意图；为空时反思者按默认流程自主审视")] string? questionPrompt = null,
        ToolCallContext context = null!)
    {
        if (string.IsNullOrWhiteSpace(archiveId))
            return ToolResult.Error(context.ToolCallId, "缺少参数: archiveId");

        if (ReflectionRuntime.StartRequested is null)
            return ToolResult.Error(context.ToolCallId, "反思功能未接入（宿主未注册反思启动回调）");

        try
        {
            ReflectionRuntime.StartRequested(archiveId, questionPrompt);
            return ToolResult.Success(context.ToolCallId,
                JsonSerializer.Serialize(new
                {
                    started = true,
                    archiveId,
                    hasQuestionPrompt = !string.IsNullOrWhiteSpace(questionPrompt),
                }));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"发起反思失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 反思完成——表达"结束优化"。经 ReflectionRuntime.FinishRequested 转发宿主销毁反思 agent（不归档）。
    /// 反思者在完成全部片段优化后调用。
    /// </summary>
    [ToolFunction("反思完成：表达本次提示词优化结束。系统将销毁反思 agent（不归档）。完成全部片段优化后调用。")]
    public static ToolResult FinishReflection(ToolCallContext context = null!)
    {
        if (ReflectionRuntime.FinishRequested is null)
            return ToolResult.Error(context.ToolCallId, "反思功能未接入（宿主未注册反思完成回调）");

        try
        {
            ReflectionRuntime.FinishRequested(context.Agent.Id);
            return ToolResult.Success(context.ToolCallId,
                JsonSerializer.Serialize(new { finished = true }));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"反思完成处理失败: {ex.Message}");
        }
    }

    /// <summary>统计 needle 在 haystack 中出现的次数。</summary>
    private static int CountOccurrences(string haystack, string needle)
    {
        if (string.IsNullOrEmpty(needle))
            return 0;
        var count = 0;
        var index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }
}
