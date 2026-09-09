using Orange.Ams.Modules;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;

namespace Orange.Ams;

/// <summary>
/// 内部委托后端模块--GrillDisabledBackendModule 子类，同一 agent 内切换 role 执行委托。
/// 特有字段：TargetRoleId（目标 RoleId）+ OriginRoleId（原 RoleId）+ ReportTcs（汇报完成信号）+ IsActive（执行中标记）。
/// 不创建子 Agent，在同一 Agent 内切换 Role。
/// 汇报经 SubmitReport 工具写入 + 触发 ReportTcs，ExecuteAsync await 后归还控制权。
/// </summary>
public sealed class InternalDelegationBackendModule : GrillDisabledBackendModule
{
    /// <summary>目标 RoleId--内部委托切换到此 Role 执行。</summary>
    public string TargetRoleId { get; private set; }

    /// <summary>原 RoleId--ExecuteAsync 记录，SubmitReport 切回此 Role。初始空串。</summary>
    public string OriginRoleId { get; internal set; }

    /// <summary>汇报完成信号（供 ExecuteAsync await + SubmitReport 触发）。</summary>
    public TaskCompletionSource<Report> ReportTcs { get; private set; }

    /// <summary>是否正在执行中（归档用）。</summary>
    public bool IsActive { get; internal set; }

    /// <summary>运行时构造。</summary>
    public InternalDelegationBackendModule(string delegationId, string delegationTypeId, string targetRoleId)
        : base(delegationId, delegationTypeId)
    {
        TargetRoleId = targetRoleId ?? throw new ArgumentNullException(nameof(targetRoleId));
        OriginRoleId = "";
        ReportTcs = new TaskCompletionSource<Report>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>读档用无参构造（反射创建空壳）。</summary>
    internal InternalDelegationBackendModule() : base()
    {
        TargetRoleId = "";
        OriginRoleId = "";
        ReportTcs = new TaskCompletionSource<Report>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>创建附着的 System：InternalDelegationBackendSystem。</summary>
    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        yield return new InternalDelegationBackendSystem(this, owner);
    }

    /// <summary>
    /// 内部委托汇报归属生成委托的原 role（OriginRoleId），使切回原 role 后汇报可见。
    /// OriginRoleId 未设置时回退基类默认（当前 role）。
    /// </summary>
    protected override string? ResolveReportOwnerRoleId()
        => !string.IsNullOrEmpty(OriginRoleId) ? OriginRoleId : base.ResolveReportOwnerRoleId();

    /// <summary>
    /// 失败收尾（IQ6，思考截断续写不收敛降级报错时由 RunFlowSystem 调用）——
    /// 与 SubmitReport 参数解析失败分支（DelegationTools.RecoverSubmitReportParseError）同构：
    /// WriteReport(Failure) + 切回原 role + ReportTcs 完成 + 注销 ContextManagerRole handler。
    /// 幂等：非活跃或已汇报时跳过（避免重复收尾）。
    /// </summary>
    public void FailActive(string reason)
    {
        if (!IsActive || HasReport)
            return;
        IsActive = false;

        var errorJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            error = reason,
            summary = "内部委托失败（思考截断续写不收敛）"
        });

        WriteReport("Failure", errorJson);

        // 切回原 role（R9：role 切换是同步副作用）
        if (!string.IsNullOrEmpty(OriginRoleId))
            Owner?.Role?.RoleSwitchSystem?.SwitchRole(OriginRoleId);

        ReportTcs.TrySetResult(new Report("Failure", errorJson));

        // 上下文维护委托：注销 ContextManagerRole role handler，恢复默认可见性
        if (Owner?.GetModule<CompressionModule>() is not null)
            Owner.GetModule<RecordPostProcessModule>()?.UnregisterRoleHandler("ContextManagerRole");
    }

    // ═══════════════════════════════════════════
    //  存档/读档--追加 role 状态
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        base.WriteArchive(writer);
        writer.Write("originRoleId", OriginRoleId);
        writer.Write("targetRoleId", TargetRoleId);
        writer.Write("isActive", IsActive);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        base.ReadArchive(reader);
        OriginRoleId = reader.ReadString("originRoleId");
        TargetRoleId = reader.ReadString("targetRoleId");
        IsActive = reader.ReadBool("isActive");
        // 重建 ReportTcs（运行时对象不存档）
        ReportTcs = new TaskCompletionSource<Report>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <inheritdoc />
    protected internal override void OnDestroy()
    {
        base.OnDestroy();
        // 若 ReportTcs 未完成，SetResult 为 Failure Report（防止 ExecuteAsync 永久挂起）
        ReportTcs.TrySetResult(new Report("Failure",
            """{"error":"internal_delegation_destroyed","summary":"内部委托后端被销毁"}"""));
    }
}
