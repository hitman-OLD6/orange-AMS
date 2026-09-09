using Orange.Ams.Tools;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 多阶段委托后端工具集--内置静态工具类。
/// AdvancePhase 经 PhaseManagementModule 直接查找（不再经 DelegationModule 间接路径）。
/// EnterDevelopmentCycle / ReturnToDaily 用于 LPP Phase 0 <-> 开发循环的切换。
/// UpdatePlan 的 HistoryRetentionCount=1 确保对话历史只保留最近一次计划更新（滚动保留），上下文只有一份计划全文。
/// </summary>
[ToolPackage("phased-planning")]
public static class PhasedPlanningTools
{
    /// <summary>
    /// 推进到下一任务阶段。仅在当前阶段有出转换时可见（由 PhaseManagementModule 贡献）。
    /// 调用后切换到下一阶段的 Role 和工具集。
    /// </summary>
    [ToolFunction("推进到下一任务阶段。调用后切换到下一阶段的 Role 和工具集。")]
    public static ToolResult AdvancePhase(ToolCallContext context = null!)
    {
        var phaseMgmt = context.Agent.GetModule<PhaseManagementModule>();
        if (phaseMgmt is null)
            return ToolResult.Error(context.ToolCallId, "不在多阶段环境中");

        var (success, error) = phaseMgmt.TryAdvance();
        if (!success)
            return ToolResult.Error(context.ToolCallId, error ?? "阶段推进失败");

        var phaseIndex = phaseMgmt.CurrentPhaseIndex;
        var roleId = phaseMgmt.PhaseRoleIds[phaseIndex];
        return ToolResult.Success(context.ToolCallId,
            $"已推进到 Phase {phaseIndex} ({roleId})");
    }

    /// <summary>
    /// 从日常维护阶段进入开发循环（Phase 0 -> Phase 1）。仅 Phase 0 可见。
    /// 调用后切换到开发循环第一阶段的 Role 和工具集。
    /// </summary>
    [ToolFunction("从日常维护进入开发循环。调用后切换到信息收集阶段的 Role 和工具集。")]
    public static ToolResult EnterDevelopmentCycle(ToolCallContext context = null!)
    {
        var phaseMgmt = context.Agent.GetModule<PhaseManagementModule>();
        if (phaseMgmt is null)
            return ToolResult.Error(context.ToolCallId, "不在多阶段环境中");

        var (success, error) = phaseMgmt.TryEnterDevelopmentCycle();
        if (!success)
            return ToolResult.Error(context.ToolCallId, error ?? "进入开发循环失败");

        var phaseIndex = phaseMgmt.CurrentPhaseIndex;
        var roleId = phaseMgmt.PhaseRoleIds[phaseIndex];
        return ToolResult.Success(context.ToolCallId,
            $"已进入开发循环，当前为 Phase {phaseIndex} ({roleId})");
    }

    /// <summary>
    /// 从验收阶段回归日常维护阶段（Phase 4 -> Phase 0）。仅 Phase 4 可见。
    /// 调用后切换到日常维护阶段的 Role 和工具集，并重置循环计数器。
    /// </summary>
    [ToolFunction("验收通过后回归日常维护模式。调用后切换到日常维护阶段的 Role 和工具集，循环计数器重置。")]
    public static ToolResult ReturnToDaily(ToolCallContext context = null!)
    {
        var phaseMgmt = context.Agent.GetModule<PhaseManagementModule>();
        if (phaseMgmt is null)
            return ToolResult.Error(context.ToolCallId, "不在多阶段环境中");

        var (success, error) = phaseMgmt.TryReturnToDaily();
        if (!success)
            return ToolResult.Error(context.ToolCallId, error ?? "回归日常维护失败");

        var phaseIndex = phaseMgmt.CurrentPhaseIndex;
        var roleId = phaseMgmt.PhaseRoleIds[phaseIndex];
        return ToolResult.Success(context.ToolCallId,
            $"已回归日常维护，当前为 Phase {phaseIndex} ({roleId})");
    }

    /// <summary>
    /// 更新计划文档。计划全文存入 PlanDocumentModule，经上下文贡献注入到 plan section。
    /// 对话历史只保留最近一次调用（滚动保留 HistoryRetentionCount），避免上下文膨胀。
    /// </summary>
    [ToolFunction(
        "更新计划文档。传入完整的计划文本（含任务列表、依赖关系、完成状态）。计划全文会注入到上下文中供后续参考。",
        HistoryRetentionCount = 1)]
    public static ToolResult UpdatePlan(
        [ToolParameter("重写后的计划全文内容（参考记忆里的原文来重写）")] string content_to_overwrite,
        ToolCallContext context = null!)
    {
        var planModule = context.Agent.GetModule<PlanDocumentModule>();
        if (planModule is null)
            return ToolResult.Error(context.ToolCallId, "无计划文档模块");

        planModule.SetPlan(content_to_overwrite);
        return ToolResult.Success(context.ToolCallId,
            """{"status":"success","message":"计划已更新"}""");
    }
}
