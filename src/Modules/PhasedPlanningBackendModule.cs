using System.Text.Json.Nodes;

using Orange.Ams.Serialization;

namespace Orange.Ams;

/// <summary>
/// 多阶段委托后端模块--GrillCapableBackendModule 子类（non-sealed）。
/// 重构后仅保留委托后端执行职责：child agent 生命周期管理（创建/启动/await/归档/汇报）。
/// 阶段管理逻辑由 PhaseManagementModule 承载（由 System 创建并注册到 child agent）。
/// 持 PhaseConfig 供 System 初始创建 PhaseManagementModule（非持久化，读档后 System 从已恢复的 PhaseManagementModule 读取）。
/// 继承 GrillCapableBackendModule 以支持 grill 模式对齐流程。
/// </summary>
public class PhasedPlanningBackendModule : GrillCapableBackendModule
{
    /// <summary>子 Agent 的 Id（持久化）。</summary>
    public Guid ChildAgentId { get; internal set; }

    /// <summary>子 Agent Id（供基类汇报事件识别）。</summary>
    public override Guid ResolveChildAgentId() => ChildAgentId;

    /// <summary>子 Agent 终止开关（运行时，不持久化）。</summary>
    public CancellationTokenSource LinkedCts { get; internal set; } = new();

    /// <summary>
    /// 阶段管理配置（非持久化，供 System 初始创建 PhaseManagementModule）。
    /// 读档后为 null--System 从已恢复的 PhaseManagementModule 读取阶段状态。
    /// </summary>
    internal PhaseManagementConfig? PhaseConfig { get; set; }

    /// <summary>运行时构造。</summary>
    public PhasedPlanningBackendModule(string delegationId, string delegationTypeId, PhaseManagementConfig phaseConfig)
        : base(delegationId, delegationTypeId)
    {
        PhaseConfig = phaseConfig ?? throw new ArgumentNullException(nameof(phaseConfig));
    }

    /// <summary>读档用无参构造（反射创建空壳）。</summary>
    internal PhasedPlanningBackendModule() : base()
    {
    }

    /// <summary>创建附着的 System：PhasedPlanningBackendSystem。</summary>
    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        yield return new PhasedPlanningBackendSystem(this, owner);
    }

    // ═══════════════════════════════════════════
    //  存档/读档--仅持久化 childAgentId
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        base.WriteArchive(writer);
        writer.Write("childAgentId", ChildAgentId);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        base.ReadArchive(reader);
        ChildAgentId = reader.ReadGuid("childAgentId");
        // 重建 LinkedCts
        LinkedCts.Dispose();
        LinkedCts = new CancellationTokenSource();
    }

    /// <inheritdoc />
    protected internal override void OnDestroy()
    {
        base.OnDestroy();
        LinkedCts.Cancel();
        LinkedCts.Dispose();
    }
}
