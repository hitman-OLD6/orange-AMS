using System.Text;
using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 阶段管理模块--普通模块，IContextContributor(105) + IToolVisibilityContributor。
/// 持 CurrentPhaseIndex + PhaseRoleIds + LoopCount/MaxLoopCount + ExitPhaseIndex。
/// 阶段转换目标由各 RoleDefinition.AdvanceTargetRoleId 声明（每阶段自描述后续阶段）。
/// 提供阶段转换（TryAdvance/TryTransitionTo）、共享可见性注册、阶段信息注入。
/// 委托后端场景由 PhasedPlanningBackendSystem 创建并注册到 child agent；LPP 场景由宿主注册到根 Agent。
/// </summary>
[ContextContributor(105)]
public sealed class PhaseManagementModule : ModuleBase, IContextContributor, IToolVisibilityContributor
{
    /// <summary>当前阶段索引（0 基，持久化）。</summary>
    public int CurrentPhaseIndex { get; private set; }

    /// <summary>各阶段 RoleId 数组（持久化）。</summary>
    public string[] PhaseRoleIds { get; private set; }

    /// <summary>当前循环计数（持久化）。</summary>
    public int LoopCount { get; private set; }

    /// <summary>最大循环次数，null = 无上限（持久化）。</summary>
    public int? MaxLoopCount { get; private set; }

    /// <summary>退出态阶段索引，null = 无退出概念（持久化）。LPP 配置为验收阶段索引。</summary>
    public int? ExitPhaseIndex { get; private set; }

    /// <summary>隔离阶段索引列表--这些阶段不参与共享可见性（持久化）。</summary>
    public int[] IsolatedPhaseIndices { get; private set; }

    /// <summary>隐藏阶段索引列表--这些阶段的记录对其他阶段不可见，但自身仍可见所有非隔离阶段（持久化）。</summary>
    public int[] HiddenPhaseIndices { get; private set; }

    /// <summary>日常维护阶段索引，null = 无日常维护概念（持久化）。EnterDevelopmentCycle 从此阶段+1进入，ReturnToDaily 回归此阶段。</summary>
    public int? DailyPhaseIndex { get; private set; }

    /// <summary>验收阶段索引，null = 无验收分支概念（持久化）。ReturnToDaily 仅在此阶段可见，AdvancePhase 在达 MaxLoopCount 时隐藏。</summary>
    public int? ReviewPhaseIndex { get; private set; }

    /// <summary>共享可见性 handler 是否已注册（运行时，不持久化）。</summary>
    private bool _handlersRegistered;

    /// <summary>运行时构造。</summary>
    public PhaseManagementModule(PhaseManagementConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        PhaseRoleIds = config.PhaseRoleIds ?? throw new ArgumentNullException(nameof(config.PhaseRoleIds));
        MaxLoopCount = config.MaxLoopCount;
        ExitPhaseIndex = config.ExitPhaseIndex;
        IsolatedPhaseIndices = config.IsolatedPhaseIndices ?? [];
        HiddenPhaseIndices = config.HiddenPhaseIndices ?? [];
        DailyPhaseIndex = config.DailyPhaseIndex;
        ReviewPhaseIndex = config.ReviewPhaseIndex;
    }

    /// <summary>读档用无参构造（反射创建空壳）。</summary>
    internal PhaseManagementModule()
    {
        PhaseRoleIds = [];
        IsolatedPhaseIndices = [];
        HiddenPhaseIndices = [];
    }

    // ═══════════════════════════════════════════
    //  阶段转换
    // ═══════════════════════════════════════════

    /// <summary>
    /// 从当前 Role 的 AdvanceTargetRoleId 读取目标阶段，自动推进。
    /// 无 AdvanceTargetRoleId -> 错误"已是最后阶段"。
    /// </summary>
    public (bool success, string? error) TryAdvance()
    {
        var targetRoleId = Owner?.Role?.RoleDefinition?.AdvanceTargetRoleId;
        if (string.IsNullOrEmpty(targetRoleId))
            return (false, "已是最后阶段，无可用转换");

        var targetIndex = Array.IndexOf(PhaseRoleIds, targetRoleId);
        if (targetIndex < 0)
            return (false, $"目标阶段 RoleId '{targetRoleId}' 不在 PhaseRoleIds 中");

        return TryTransitionTo(targetIndex);
    }

    /// <summary>
    /// 转换到指定目标阶段。
    /// 1. 校验 target 匹配当前 Role 的 AdvanceTargetRoleId
    /// 2. 若 target < CurrentPhaseIndex：递增 LoopCount，检查 MaxLoopCount
    /// 3. 经 RoleModule.SwitchRole 同步切换 Role
    /// 4. 更新 CurrentPhaseIndex
    /// </summary>
    public (bool success, string? error) TryTransitionTo(int targetPhaseIndex)
    {
        if (targetPhaseIndex < 0 || targetPhaseIndex >= PhaseRoleIds.Length)
            return (false, $"目标阶段索引 {targetPhaseIndex} 越界");

        // 门控：有活跃的内部委托（如上下文压缩）时拒绝阶段切换。
        // 防止 AdvancePhase 与 RequestContextCompression 在同一轮并行调用时，
        // RoleSwitchSignal 覆盖同步 Role 切换导致 Role/Phase 不一致。
        if (Owner?.DelegationHandler?.HasActiveInternalDelegation() == true)
            return (false, "当前有活跃的内部委托（如上下文压缩），不能推进阶段。请等待委托完成后再调用 AdvancePhase。");

        var advanceTargetRoleId = Owner?.Role?.RoleDefinition?.AdvanceTargetRoleId;
        if (string.IsNullOrEmpty(advanceTargetRoleId))
            return (false, "当前阶段无 AdvancePhase 目标");

        if (PhaseRoleIds[targetPhaseIndex] != advanceTargetRoleId)
            return (false, $"目标阶段 {PhaseRoleIds[targetPhaseIndex]} 不是当前阶段的 AdvancePhase 目标 ({advanceTargetRoleId})");

        // 循环计数：目标 phase index < 当前 -> 回退 = 循环重启
        if (targetPhaseIndex < CurrentPhaseIndex)
        {
            if (MaxLoopCount is { } max && LoopCount >= max)
                return (false, $"已达最大循环次数 {max}，请直接回复用户汇报未达标状态");

            LoopCount++;
        }

        // 同步切换 Role
        var targetRoleId = PhaseRoleIds[targetPhaseIndex];
        Owner?.Role?.SwitchRole(targetRoleId);

        CurrentPhaseIndex = targetPhaseIndex;
        return (true, null);
    }

    /// <summary>
    /// 从日常维护阶段进入开发循环（Phase 0 -> Phase 1）。
    /// 目标索引 = DailyPhaseIndex + 1。不递增 LoopCount。绕过 AdvanceTargetRoleId 校验。
    /// </summary>
    public (bool success, string? error) TryEnterDevelopmentCycle()
    {
        if (DailyPhaseIndex is not { } daily)
            return (false, "无日常维护阶段配置，不能进入开发循环");

        if (CurrentPhaseIndex != daily)
            return (false, "当前不在日常维护阶段，不能进入开发循环");

        var targetIndex = daily + 1;
        if (targetIndex >= PhaseRoleIds.Length)
            return (false, "开发循环起始阶段索引越界");

        if (Owner?.DelegationHandler?.HasActiveInternalDelegation() == true)
            return (false, "当前有活跃的内部委托（如上下文压缩），不能推进阶段。请等待委托完成后再调用。");

        var targetRoleId = PhaseRoleIds[targetIndex];
        Owner?.Role?.SwitchRole(targetRoleId);
        CurrentPhaseIndex = targetIndex;
        return (true, null);
    }

    /// <summary>
    /// 从验收阶段回归日常维护阶段（Phase 4 -> Phase 0）。
    /// 重置 LoopCount = 0。绕过 AdvanceTargetRoleId 校验。
    /// </summary>
    public (bool success, string? error) TryReturnToDaily()
    {
        if (DailyPhaseIndex is not { } daily)
            return (false, "无日常维护阶段配置，不能回归日常维护");

        if (CurrentPhaseIndex == daily)
            return (false, "当前已在日常维护阶段");

        if (Owner?.DelegationHandler?.HasActiveInternalDelegation() == true)
            return (false, "当前有活跃的内部委托（如上下文压缩），不能推进阶段。请等待委托完成后再调用。");

        var targetRoleId = PhaseRoleIds[daily];
        Owner?.Role?.SwitchRole(targetRoleId);
        CurrentPhaseIndex = daily;
        LoopCount = 0;
        return (true, null);
    }

    /// <summary>重置到初始阶段（Phase 0），用于 ReactivateAsync replace 模式。</summary>
    public void ResetToInitialPhase()
    {
        CurrentPhaseIndex = 0;
        LoopCount = 0;
    }

    /// <summary>
    /// 用户输入通知--由 AgentFlowModule.SubmitUserInput 调用。
    /// 如果当前处于退出态（ExitPhaseIndex 有值且 CurrentPhaseIndex == ExitPhaseIndex），重置 LoopCount。
    /// 用于 LPP 热重启：退出循环后用户新消息到来时自动重置循环计数器。
    /// </summary>
    public void NotifyUserInput()
    {
        if (ExitPhaseIndex is { } exitPhase && CurrentPhaseIndex == exitPhase)
        {
            LoopCount = 0;
        }
    }

    /// <summary>当前阶段是否有 AdvancePhase 目标（从 Role 的 AdvanceTargetRoleId 判断）。</summary>
    private bool HasAdvanceTarget =>
        !string.IsNullOrEmpty(Owner?.Role?.RoleDefinition?.AdvanceTargetRoleId);

    // ═══════════════════════════════════════════
    //  IContextContributor
    // ═══════════════════════════════════════════

    /// <summary>
    /// 构建上下文：注入 "phase" section（当前阶段信息+可推进目标）。
    /// 首次调用时延迟注册共享可见性 handler（_handlersRegistered 标志保证只注册一次）。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        // 延迟注册共享可见性 handler
        if (!_handlersRegistered)
        {
            RegisterSharedVisibilityHandlers();
            _handlersRegistered = true;
        }

        var buildId = Guid.NewGuid().ToString();
        var sb = new StringBuilder();
        sb.AppendLine("## 阶段信息");
        sb.AppendLine($"当前阶段: Phase {CurrentPhaseIndex} ({PhaseRoleIds[CurrentPhaseIndex]})");

        var advanceTargetRoleId = Owner?.Role?.RoleDefinition?.AdvanceTargetRoleId;
        if (!string.IsNullOrEmpty(advanceTargetRoleId))
        {
            var targetIndex = Array.IndexOf(PhaseRoleIds, advanceTargetRoleId);
            sb.AppendLine($"可推进到: Phase {targetIndex} ({advanceTargetRoleId}) -- 调用 AdvancePhase");
        }
        else if (DailyPhaseIndex == CurrentPhaseIndex)
        {
            sb.AppendLine($"可进入: Phase {CurrentPhaseIndex + 1} 开发循环 ({PhaseRoleIds[CurrentPhaseIndex + 1]}) -- 调用 EnterDevelopmentCycle");
        }
        else
        {
            sb.AppendLine("当前为终态阶段，无可用转换。请完成当前任务并提交汇报或回复用户。");
        }

        if (MaxLoopCount is { } max)
            sb.AppendLine($"循环进度: {LoopCount}/{max}");

        var fragment = new Fragment(buildId + "#f0", sb.ToString());
        var message = new Message(buildId + "#phase", AuthorRole.System, new[] { fragment });
        message.Tags.Add("phase-info");
        message.Owner = this;
        var entry = new SingleMessageEntry(buildId + "#phase-entry", message);
        operations.Add(new InjectOperation("phase", entry));
        return operations;
    }

    // ═══════════════════════════════════════════
    //  IToolVisibilityContributor
    // ═══════════════════════════════════════════

    /// <summary>
    /// 根据当前阶段和配置动态贡献工具可见性：
    /// - Phase 0 (DailyPhaseIndex): 贡献 EnterDevelopmentCycle
    /// - Phase 4 (ReviewPhaseIndex): 贡献 ReturnToDaily + 条件贡献 AdvancePhase（LoopCount < MaxLoopCount）
    /// - 其他有 AdvanceTargetRoleId 的阶段: 贡献 AdvancePhase
    /// - 终态阶段: 空集
    /// </summary>
    public IReadOnlyCollection<string> GetVisibleTools()
    {
        var tools = new List<string>();

        // Phase 0 (日常维护): 可见 EnterDevelopmentCycle
        if (DailyPhaseIndex is { } daily && CurrentPhaseIndex == daily)
        {
            tools.Add("ams_EnterDevelopmentCycle");
            return tools;
        }

        // Phase 4 (验收): 可见 ReturnToDaily + 条件可见 AdvancePhase
        if (ReviewPhaseIndex is { } review && CurrentPhaseIndex == review)
        {
            tools.Add("ams_ReturnToDaily");
            // 达 MaxLoopCount 时隐藏 AdvancePhase，强制只能 ReturnToDaily
            if (MaxLoopCount is null || LoopCount < MaxLoopCount)
                tools.Add("ams_AdvancePhase");
            return tools;
        }

        // 其他阶段: 有 AdvanceTargetRoleId 时可见 AdvancePhase
        if (HasAdvanceTarget)
            tools.Add("ams_AdvancePhase");

        return tools;
    }

    // ═══════════════════════════════════════════
    //  共享阶段可见性
    // ═══════════════════════════════════════════

    /// <summary>
    /// 为所有非隔离阶段 RoleId 注册共享可见性 handler。
    /// 隔离阶段（IsolatedPhaseIndices 中指定的阶段）不注册共享 handler，退回到 RecordPostProcessModule 的默认
    /// 隔离逻辑（_defaultHandler）--只能看到自己 RoleId + UserInput 的记录。
    /// 共享 handler 保留 PhaseRoleIds 范围内 + UserInput 的记录，排除外部 Role 记录（如 GrillAlignerRole）。
    /// </summary>
    private void RegisterSharedVisibilityHandlers()
    {
        if (Owner is null) return;

        var postProcess = Owner.GetModule<Modules.RecordPostProcessModule>();
        if (postProcess is null) return;

        var isolatedRoleIds = new HashSet<string>(
            IsolatedPhaseIndices.Select(i => PhaseRoleIds[i]));
        var hiddenRoleIds = new HashSet<string>(
            HiddenPhaseIndices.Select(i => PhaseRoleIds[i]));

        // 全量 allowedOwnerIds（隐藏阶段自身使用）：非隔离 PhaseRoleIds + UserInput
        // 排除隔离阶段 RoleId，确保隐藏阶段也看不到隔离阶段（双向隔离）
        var fullAllowedOwnerIds = new HashSet<string>(
            PhaseRoleIds.Where(r => !isolatedRoleIds.Contains(r))) { "UserInput" };
        // 排除隐藏阶段后的 allowedOwnerIds（普通阶段使用）：非隐藏 PhaseRoleIds + UserInput
        var visibleOwnerIds = new HashSet<string>(
            PhaseRoleIds.Where(r => !hiddenRoleIds.Contains(r))) { "UserInput" };

        foreach (var roleId in PhaseRoleIds)
        {
            // 隔离阶段：显式注册限制性 handler，仅允许自己 + UserInput 的记录
            if (isolatedRoleIds.Contains(roleId))
            {
                var selfOnly = new HashSet<string> { roleId, "UserInput" };
                postProcess.RegisterRoleHandler(roleId, (ConversationRecord record, string _) =>
                {
                    if (!string.IsNullOrEmpty(record.OwnerRoleId) && !selfOnly.Contains(record.OwnerRoleId))
                        return Array.Empty<ContainerEntry>();
                    return new[] { new SingleMessageEntry(Guid.NewGuid().ToString(), record.ToMessage()) };
                });
                continue;
            }

            // 隐藏阶段自身：能看到所有阶段的记录
            // 普通阶段：看不到隐藏阶段的记录
            var allowed = hiddenRoleIds.Contains(roleId) ? fullAllowedOwnerIds : visibleOwnerIds;

            postProcess.RegisterRoleHandler(roleId, (ConversationRecord record, string _) =>
            {
                if (!string.IsNullOrEmpty(record.OwnerRoleId) && !allowed.Contains(record.OwnerRoleId))
                    return Array.Empty<ContainerEntry>();
                return new[] { new SingleMessageEntry(Guid.NewGuid().ToString(), record.ToMessage()) };
            });
        }
    }

    // ═══════════════════════════════════════════
    //  存档/读档
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        writer.Write("currentPhaseIndex", CurrentPhaseIndex);
        writer.Write("loopCount", LoopCount);
        if (MaxLoopCount is { } maxLoop)
            writer.Write("maxLoopCount", maxLoop);
        if (ExitPhaseIndex is { } exitPhase)
            writer.Write("exitPhaseIndex", exitPhase);
        if (IsolatedPhaseIndices.Length > 0)
            writer.Write("isolatedPhaseIndices", new JsonArray(IsolatedPhaseIndices.Select(i => (JsonNode)i).ToArray()));
        if (HiddenPhaseIndices.Length > 0)
            writer.Write("hiddenPhaseIndices", new JsonArray(HiddenPhaseIndices.Select(i => (JsonNode)i).ToArray()));
        if (DailyPhaseIndex is { } daily)
            writer.Write("dailyPhaseIndex", daily);
        if (ReviewPhaseIndex is { } review)
            writer.Write("reviewPhaseIndex", review);
        writer.Write("phaseRoleIds", new JsonArray(PhaseRoleIds.Select(r => (JsonNode)r).ToArray()));
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        CurrentPhaseIndex = reader.ReadInt("currentPhaseIndex");
        LoopCount = reader.ReadInt("loopCount");
        MaxLoopCount = reader.ReadNullableInt("maxLoopCount");
        ExitPhaseIndex = reader.ReadNullableInt("exitPhaseIndex");
        IsolatedPhaseIndices = reader.ReadArray("isolatedPhaseIndices")?.Select(n => n!.GetValue<int>()).ToArray() ?? [];
        HiddenPhaseIndices = reader.ReadArray("hiddenPhaseIndices")?.Select(n => n!.GetValue<int>()).ToArray() ?? [];
        DailyPhaseIndex = reader.ReadNullableInt("dailyPhaseIndex");
        ReviewPhaseIndex = reader.ReadNullableInt("reviewPhaseIndex");
        PhaseRoleIds = reader.ReadArray("phaseRoleIds")?.Select(n => n!.GetValue<string>()).ToArray() ?? [];
    }
}
