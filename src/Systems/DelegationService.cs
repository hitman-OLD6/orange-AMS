using Orange.Ams.Handles;
using Orange.Ams.Serialization;

namespace Orange.Ams.Systems;

/// <summary>
/// 委托后端服务抽象基类——"创建子 agent"的委托后端任务级服务（I1 裁定 a）。
/// 不再实现 <see cref="ISystem"/>（不附着 agent 模块），由 [agent 任务](../../Handles/CONTEXT.md)（AT）持有、由句柄控制。
/// 每委托一个服务实例，持该委托的执行状态（服务字段迁移 I2 裁定 a）。
/// 服务 = 委托进行中的临时编排器，不跨委托存续（读档/唤醒时新建服务实例，I3 裁定 a）。
/// 持发起 agent 引用（Owner）+ 委托执行状态字段；汇报数据随子 agent 的 DelegationModule 持久化（Q9 裁定 a）。
/// </summary>
public abstract class DelegationService
{
    /// <summary>发起 agent（服务所属的委托发起方）。</summary>
    public Agent Owner { get; }

    /// <summary>委托唯一标识。</summary>
    public string DelegationId { get; }

    /// <summary>委托类型 TypeId。</summary>
    public string DelegationTypeId { get; }

    /// <summary>原始委托 JSON 内容（供服务格式化委托）。</summary>
    public string DelegationJson { get; set; }

    /// <summary>委托 layer 标识（ADR 0027）——父侧阻塞执行表中该委托所属的 layer。</summary>
    public string? LayerId { get; set; }

    /// <summary>发起委托的工具调用 ID（SubmitDelegation/LoadAgentArchive），用于汇报定位注入。</summary>
    public string? ToolCallId { get; set; }

    /// <summary>本次委托是否使用 grill 对齐流程（由 SubmitDelegation useGrill 参数设置）。</summary>
    public bool UseGrill { get; set; }

    /// <summary>grill 绑定 ID（taskGrillEnabled 时生成，用于文档绑定）。null = 非 grill 任务。</summary>
    public string? GrillBindingId { get; set; }

    /// <summary>归档瞬态：子 agent 存档的相对路径（归档时设置，调用后重置为 null，不持久化）。</summary>
    public string? ArchiveRelativePath { get; set; }

    /// <summary>归档瞬态：子 agent 归档原因覆盖（主 agent 自动存档递归时设置，不持久化）。</summary>
    public ArchiveReason? ArchiveReasonOverride { get; set; }

    /// <summary>用户取消标记（运行时，不存档）。OnUserCancel 设为 true，ExecuteAsync catch 块据此区分汇报类型。</summary>
    public bool IsUserCancelled { get; private set; }

    /// <summary>
    /// 服务级取消源（2026-08-16 新增，中止过快修复）——服务实例自持的 CTS，构造时创建。
    /// 子 agent 的 linkedCts 从 <see cref="ServiceCts"/> 链接，使 <see cref="Abort"/> 在编排任何阶段
    /// （即使 LinkedCts 尚未创建、句柄尚未 Initialize）都能立即传播取消。
    /// </summary>
    public CancellationTokenSource ServiceCts { get; } = new();

    /// <summary>
    /// 中断委托——取消服务级取消源，传播到子 agent（linkedCts → 句柄 ct → RunFlowSystem）。
    /// 服务子类可覆写追加清理；基类默认仅取消 <see cref="ServiceCts"/>。
    /// </summary>
    public virtual void Abort()
    {
        try
        {
            ServiceCts.Cancel();
        }
        catch
        {
            // 吞没取消异常
        }
    }

    /// <summary>委托句柄（运行时对象，不存档——读档重建）。</summary>
    public AgentHandle? Handle { get; set; }

    /// <summary>此后端服务是否支持 grill 模式（服务类后端均支持；GrillBackend 自身 false 防嵌套死锁，但其为模块类后端不走服务）。</summary>
    public virtual bool CanUseGrill => true;

    /// <summary>构造委托后端服务。</summary>
    protected DelegationService(Agent owner, string delegationId, string delegationTypeId, DelegationRequest request)
    {
        Owner = owner ?? throw new ArgumentNullException(nameof(owner));
        DelegationId = delegationId ?? throw new ArgumentNullException(nameof(delegationId));
        DelegationTypeId = delegationTypeId ?? throw new ArgumentNullException(nameof(delegationTypeId));
        ArgumentNullException.ThrowIfNull(request);
        DelegationJson = request.DelegationJson ?? throw new ArgumentNullException(nameof(request.DelegationJson));
        LayerId = request.LayerId;
        UseGrill = request.UseGrill;
        ToolCallId = request.ToolCallId;
    }

    /// <summary>标记用户取消（单 agent 中断逻辑）。</summary>
    public void MarkUserCancelled() => IsUserCancelled = true;

    /// <summary>设置句柄（由协调入口创建服务后注入）。</summary>
    public void SetHandle(AgentHandle handle) => Handle = handle;

    /// <summary>重置唤醒状态（唤醒时调用）。</summary>
    public void ResetForReactivate()
    {
        IsUserCancelled = false;
    }

    /// <summary>解析当前委托类型的后端超时：BackendConfig.TimeoutSeconds ?? DefaultDelegationTimeout。</summary>
    protected TimeSpan ResolveBackendTimeout()
    {
        var def = DelegationTypeRegistry.Get(DelegationTypeId);
        var config = BackendConfigResolver.Resolve(def?.BackendDefinitionId ?? "", def?.BackendConfigJson);
        if (config?.TimeoutSeconds is { } seconds)
            return TimeSpan.FromSeconds(seconds);
        return Owner.Config!.DefaultDelegationTimeout;
    }

    /// <summary>
    /// 判断当前 owner 是否启用 grill 模式。
    /// 经 ConfigSystem 向上搜索 agent 树：本 agent -> 查 TaskConfigModule.EnableGrillMode -> 无则向上递归到根。
    /// </summary>
    protected bool IsGrillModeEnabled()
    {
        var current = Owner;
        while (current is not null)
        {
            var tcm = current.GetModule<TaskConfigModule>();
            if (tcm is not null && tcm.EnableGrillMode)
                return true;
            var dm = current.GetModule<DelegationModule>();
            if (dm is null) break;
            current = AgentRegistry.Get(dm.ParentAgentId);
        }
        return false;
    }
}
