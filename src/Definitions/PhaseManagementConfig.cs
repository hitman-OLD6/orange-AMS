namespace Orange.Ams;

/// <summary>
/// 阶段管理配置--被委托后端和 LPP 根 Agent 共享的阶段转换配置数据。
/// 持 PhaseRoleIds（各阶段 RoleId）+ MaxLoopCount（循环上限）+ ExitPhaseIndex（退出态）。
/// 阶段转换目标由各 RoleDefinition.AdvanceTargetRoleId 声明，不再使用集中式 OutTransitions 数组。
/// 线性推进：PlannerPlanningRole->PlannerExecutionRole->PlannerVerificationRole（末阶段无 AdvanceTargetRoleId）。
/// 循环回退：LppDailyRole(Phase 0)->LppInfoRole->LppPlanningRole->LppExecutionRole->LppReviewRole->LppAftermathRole->LppInfoRole，MaxLoopCount=5。
/// LPP Phase 0 日常维护经 EnterDevelopmentCycle 进入 Phase 1，Phase 4 经 ReturnToDaily 回归 Phase 0。
/// </summary>
public sealed class PhaseManagementConfig
{
    /// <summary>各阶段对应的 RoleId 数组，按阶段顺序排列。</summary>
    public required string[] PhaseRoleIds { get; init; }

    /// <summary>
    /// 最大循环次数。null = 无上限（线性场景）。
    /// 转换目标 phase index < 当前 phase index 时递增 LoopCount。
    /// LoopCount >= MaxLoopCount 时拒绝转换。
    /// </summary>
    public int? MaxLoopCount { get; init; }

    /// <summary>
    /// 退出态阶段索引。null = 无退出概念（线性场景/child agent）。
    /// LPP 根 Agent 配置为日常维护阶段索引（Phase 0 = 0）。
    /// 在该阶段收到新 UserInput 时自动重置 LoopCount（热重启）。
    /// </summary>
    public int? ExitPhaseIndex { get; init; }

    /// <summary>
    /// 隔离阶段索引列表--这些阶段不参与共享可见性，仅看到自己的记录+UserInput，看不到其他阶段的对话历史。
    /// null = 所有阶段共享可见性（默认）。空数组有同等语义。
    /// LPP 配置为 [0]（Phase 0 日常维护双向隔离）。
    /// </summary>
    public int[]? IsolatedPhaseIndices { get; init; }

    /// <summary>
    /// 隐藏阶段索引列表--这些阶段的对话记录对其他阶段不可见（防止无用信息干扰），但隐藏阶段自身仍能看到所有非隔离阶段的记录。
    /// 与 IsolatedPhaseIndices 的区别：隔离阶段"看不到别人"，隐藏阶段"别人看不到它"。
    /// null = 无隐藏阶段（默认）。LPP 配置为 [0,5]（Phase 0 双向隔离 + Phase 5 善后隐藏）。
    /// </summary>
    public int[]? HiddenPhaseIndices { get; init; }

    /// <summary>
    /// 日常维护阶段索引。null = 无日常维护概念（线性场景/无 Phase 0）。
    /// EnterDevelopmentCycle 工具的目标阶段索引 + 1（Phase 0 + 1 = Phase 1）。
    /// ReturnToDaily 工具的目标阶段索引。
    /// LPP 配置为 0。
    /// </summary>
    public int? DailyPhaseIndex { get; init; }

    /// <summary>
    /// 验收阶段索引。null = 无验收分支概念（线性场景/无 Phase 0）。
    /// 该阶段的 AdvancePhase 在 LoopCount >= MaxLoopCount 时隐藏，只保留 ReturnToDaily。
    /// ReturnToDaily 工具仅在此阶段可见。
    /// LPP 配置为 4（Phase 4 验收 review）。
    /// </summary>
    public int? ReviewPhaseIndex { get; init; }
}
