using Orange.Ams.Handles;

namespace Orange.Ams.Systems;

/// <summary>
/// 跨 AT 汇报路由器（S2，I8 裁定 a，2026-08-24）。
/// 主通道汇报的写入点（SubmitReport 主 agent 分支 / AcceptDelegationReport）写槽后调用
/// <see cref="Deliver"/>，把汇报写入发起方（A）侧归档管理器元数据 Reports 并唤醒 A（OnChildReport）。
/// A 不活跃时跳过（尽力而为，Q9-i——汇报留 B 槽，A 激活后不自动补投）。
/// 代码事实：现有 ReportSubmitted 事件内核侧无消费者（仅 UI 跟随），管理者模式"异步注入规划者"链路实为断链，本路由器为新建。
/// </summary>
public static class MainAgentReportRouter
{
    /// <summary>
    /// 把主通道汇报路由到发起方主 agent（A）。A 活跃则写 A 侧元数据 Reports + 唤醒；否则跳过。
    /// </summary>
    /// <param name="parentAgentId">发起方主 agent Id（槽的 ParentAgentId）。</param>
    /// <param name="delegationId">委托 Id（= A 侧受理句柄 HandleId，定位元数据）。</param>
    /// <param name="reportTypeId">汇报类型标识。</param>
    /// <param name="reportJson">汇报 JSON。</param>
    /// <param name="ownerRoleId">汇报归属 RoleId（供 Role 可见性过滤）。</param>
    public static void Deliver(Guid parentAgentId, string delegationId, string reportTypeId, string reportJson, string? ownerRoleId)
    {
        var parent = AgentRegistry.Get(parentAgentId);
        if (parent is null || parent.IsDestroyed)
            return; // A 不活跃：尽力而为

        var archiveManager = parent.AgentTask?.ArchiveManager;
        var meta = archiveManager?.Find(delegationId);
        if (meta is null)
            return; // 无对应受理句柄元数据（异常/已清理）：静默

        archiveManager!.Register(meta with
        {
            Reports = meta.Reports.Append(new ReportEntry
            {
                ReportTypeId = reportTypeId,
                ReportJson = reportJson,
                OwnerRoleId = ownerRoleId,
            }).ToList(),
        });

        parent.AgentFlow?.OnChildReport();
    }
}
