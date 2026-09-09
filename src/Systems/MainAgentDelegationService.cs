using System.Text.Json;

using Orange.Ams.Handles;

namespace Orange.Ams.Systems;

/// <summary>
/// 主 agent 间委托后端服务——受理发起方主 agent 的委托（S2，2026-08-24）。
/// 目标是任意主 agent（常规 AT），三态寻址（I4/Q3c）：新建（声明入口角色）/ 活跃实例 / 归档实例（自动激活）。
/// 受理语义：加槽（目标方多委托容器）→ 触发目标主 agent → 立即 SetReport("已受理")；
/// 最终成果经 <see cref="MainAgentReportRouter"/> 异步路由回发起方。
/// 目标主 agent 长期存续，无传统唤醒/读档恢复/中止（复用走 SubmitDelegation 三态寻址）。
/// </summary>
public class MainAgentDelegationService : DelegationService, IDelegationService
{
    /// <summary>目标主 agent 的 AgentId（活跃或归档实例寻址；与 <see cref="TargetRoleId"/> 二选一）。</summary>
    public Guid? TargetAgentId { get; }

    /// <summary>新建目标 AT 的入口角色（新建寻址；与 <see cref="TargetAgentId"/> 二选一）。</summary>
    public string? TargetRoleId { get; }

    public MainAgentDelegationService(
        Agent owner, string delegationId, string delegationTypeId, DelegationRequest request,
        Guid? targetAgentId, string? targetRoleId)
        : base(owner, delegationId, delegationTypeId, request)
    {
        TargetAgentId = targetAgentId;
        TargetRoleId = targetRoleId;
    }

    /// <summary>
    /// 受理委托（I4）：三态寻址定位目标主 agent → 加槽 → 触发 → 立即 SetReport("已受理")。
    /// 目标主 agent 长期存续，不 await 其完成；句柄 = "委托已受理"确认。
    /// </summary>
    public Task ExecuteAsync(AgentHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        try
        {
            var def = DelegationTypeRegistry.Get(DelegationTypeId)
                ?? throw new InvalidOperationException($"委托类型 '{DelegationTypeId}' 未注册");
            var formattedDelegation = DelegationFormatter.Format(def, DelegationJson);

            // 三态寻址：新建（入口角色）/ 活跃实例 / 归档实例（自动激活）
            var target = ResolveTarget();

            // 加槽（目标方多委托容器）。useGrill 用三重判定最终结果（I10）：只有真正走对齐编排时才标记槽为 grill 委托，
            // 否则槽标记与对齐上下文（StartAlignment）解耦，B 会看到 AskQuestion 但临时父上下文未初始化（review 修复）。
            var delegationModule = target.GetModule<DelegationModule>()
                ?? throw new InvalidOperationException("目标主 agent 缺少多委托容器（DelegationModule）");
            bool grillAlignmentEnabled = UseGrill && CanUseGrill && IsGrillModeEnabled();
            delegationModule.AddSlot(DelegationId, DelegationTypeId, formattedDelegation, Owner.Id,
                requirementDocPath: null, useGrill: grillAlignmentEnabled);

            // 触发目标主 agent（空闲立即唤醒 / 非空闲暂存冲洗）
            if (grillAlignmentEnabled)
            {
                var grill = target.GetModule<MainAgentGrillModule>()
                    ?? throw new InvalidOperationException("目标主 agent 缺少 MainAgentGrillModule");
                grill.StartAlignment();
                target.AgentFlow!.SubmitSystemInput(
                    "新委托已到达（启用 grill 对齐），请查看 pending-delegations section 中的委托内容，先用 AskQuestion 向临时父提问阐明需求，完成后调用 CompleteAlignment 结束对齐。");
            }
            else
            {
                target.AgentFlow!.SubmitSystemInput(
                    "新委托已到达，请查看 pending-delegations section 中的委托内容并开始处理。");
            }

            // 受理成功：回填 TargetAgentId（供 A 侧句柄一览显示目标 + 读档定位子 agent）
            handle.SetTargetAgentId(target.Id);
            BackfillTargetMetadata(target.Id);

            // 受理确认（句柄完成 = 委托已受理；最终成果经 MainAgentReportRouter 异步路由回发起方）
            handle.SetReport(new Report("Success",
                JsonSerializer.Serialize(new
                {
                    accepted = true,
                    targetAgentId = target.Id,
                    delegationId = DelegationId,
                })));
        }
        catch (Exception ex)
        {
            var errorJson = JsonSerializer.Serialize(new { error = ex.Message, summary = "主 agent 委托受理失败" });
            handle.SetReport(new Report("Failure", errorJson));
            // 受理失败也要写发起方（A）侧 meta.Reports + 唤醒 A（Critical 修复）：
            // 否则 A 侧句柄元数据恒显示"进行中"、无失败汇报注入，发起方静默挂起无感知。
            MainAgentReportRouter.Deliver(Owner.Id, DelegationId, "Failure", errorJson, Owner.Role?.RoleId);
        }

        return Task.CompletedTask;
    }

    /// <summary>受理成功后回填 A 侧句柄元数据的 TargetAgentId（供"子句柄一览"显示目标）+ 标记主通道（归档系统跳过，S2 修复）。</summary>
    private void BackfillTargetMetadata(Guid targetAgentId)
    {
        var archiveManager = Owner.AgentTask?.ArchiveManager;
        var meta = archiveManager?.Find(DelegationId);
        if (meta is not null)
            archiveManager!.Register(meta with { TargetAgentId = targetAgentId, IsMainChannel = true });
    }

    /// <summary>三态寻址：新建 / 活跃实例 / 归档实例（自动激活）。</summary>
    private Agent ResolveTarget()
    {
        // 自引用守卫（Minor）：不能向自己（发起方）发起主 agent 间委托，否则形成自引用委托环
        if (TargetAgentId == Owner.Id)
            throw new InvalidOperationException("不能向自己（发起方）发起主 agent 间委托");

        if (!string.IsNullOrEmpty(TargetRoleId))
        {
            if (MainAgentProvision.CreateRequested is null)
                throw new InvalidOperationException("主通道新建入口未注册（MainAgentProvision.CreateRequested）");
            return MainAgentProvision.CreateRequested(TargetRoleId)
                ?? throw new InvalidOperationException($"新建入口角色 '{TargetRoleId}' 主 agent 失败");
        }

        if (TargetAgentId is { } agentId)
        {
            var active = AgentRegistry.Get(agentId);
            if (active is not null && !active.IsDestroyed && active.IsMainAgent)
                return active;

            if (MainAgentProvision.ActivateRequested is null)
                throw new InvalidOperationException("主通道激活入口未注册（MainAgentProvision.ActivateRequested）");
            return MainAgentProvision.ActivateRequested(agentId)
                ?? throw new InvalidOperationException($"激活主 agent '{agentId}' 失败（无归档或不可激活）");
        }

        throw new InvalidOperationException("主通道委托必须指定目标（targetAgentId 或 targetRoleId）");
    }

    /// <summary>主 agent 长期存续，不支持传统唤醒（复用走 SubmitDelegation 三态寻址）。</summary>
    public Task ReactivateAsync(AgentHandle newHandle, string mode, string? content)
        => throw new NotSupportedException("主 agent 委托不支持传统唤醒，复用请用 SubmitDelegation 三态寻址");

    /// <summary>主 agent 长期存续，不参与传统读档恢复（激活由 MainAgentProvision.ActivateRequested 承担）。</summary>
    public Task RestoreAsync(AgentHandle handle, AgentArchiveMetadata? archiveMeta = null)
        => Task.CompletedTask;

    /// <summary>主 agent 长期存续，不随单次委托中止，但释放服务级取消源（防止 fire-and-forget 服务持有 CTS 直至 GC）。</summary>
    public override void Abort()
    {
        try { ServiceCts.Cancel(); } catch { /* 吞取消异常 */ }
    }

    /// <summary>主 agent 归档由框架（AT 常规生命周期）负责，本服务不归档。</summary>
    public void Archive()
    {
        // 主 agent 归档由常规 AT 生命周期负责，不经本服务
    }
}
