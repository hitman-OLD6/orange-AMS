using System.Threading;

using Orange.Ams;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Serialization;
using Orange.Ams.Steps;
using Orange.Ams.Systems;
using Orange.Ams.Tools;

namespace Orange.Ams.Handles;

/// <summary>
/// Agent 句柄——取代委托句柄（DelegationHandle）的 agent 层运行句柄（需求-agent句柄 R2，QB1-a）。
/// 承担 TCS&lt;Report&gt; 结果呈现（TCS 独立承载）+ 控制信号传达职责（中断/归档经句柄）。
/// 两个使用场景复用同一类：
///   - 委托场景：发起者 await ReportTask 获取汇报；持后端 System 引用（QB2），Stop→归档分流（S4）、RequestArchive→Archive。
///   - 根主循环场景：宿主 await RunAsync 本身，句柄仅作控制通道（TCS 不承载结果，无人 await）。
/// </summary>
public class AgentHandle : Handle
{
    /// <summary>汇报结果 TCS（TCS 独立承载——句柄销毁后结果仍可 await）。</summary>
    private readonly TaskCompletionSource<Report> _reportTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>委托后端服务（委托场景构造注入；根主循环场景 null，QB2）。控制信号经其传达。</summary>
    internal IDelegationService? BackendSystem { get; }

    /// <summary>句柄指向的子 Agent Id（序列化字段；委托场景由后端创建子 Agent 后填充；主循环场景为自身 Id）。</summary>
    private Guid? _targetAgentId;

    /// <summary>
    /// 句柄运行主体（句柄指向的 agent，I4）——句柄持有对其的引用（归档转发 / 数据访问用）。
    /// 委托句柄 = 其指向的子 agent；根句柄 = 主 agent。删除旧 Owner（生成者/发起者）引用——父子 agent 解耦靠句柄树字典。
    /// 运行期持对象引用；序列化仍用 <see cref="TargetAgentId"/>（Guid），读档重建后填充对象引用。
    /// </summary>
    public Agent? TargetAgent { get; private set; }

    /// <summary>设置句柄运行主体引用（internal，注册/运行入口注入）。同步维护 TargetAgentId。</summary>
    internal void SetTargetAgent(Agent? targetAgent)
    {
        TargetAgent = targetAgent;
        _targetAgentId = targetAgent?.Id;
    }

    /// <summary>
    /// 最近一次归档元数据（R8/IQ7a 根句柄提取）——根句柄不入管理器（Q10b），
    /// Archive 时 registerManager 为 null 无法写管理器，元数据存此处供宿主（桥接层）写项目级归档目录。
    /// 委托句柄（registerManager 非 null）正常写管理器，不依赖此字段。
    /// </summary>
    internal AgentArchiveMetadata? LastArchiveMetadata { get; private set; }

    /// <summary>委托唯一标识（委托场景 = DelegationId；主循环场景 = 宿主指定标识）。</summary>
    public string DelegationId => HandleId;

    /// <summary>委托场景：发起者 await 此 Task 获取汇报结果（TCS 独立承载，完成即句柄销毁，结果仍可读）。</summary>
    public Task<Report> ReportTask => _reportTcs.Task;

    /// <summary>结果呈现通道（TCS 独立承载）：委托场景 = ReportTask；主循环场景无结果承载。</summary>
    public override Task Completion => _reportTcs.Task;

    /// <summary>句柄指向的子 Agent（agent 句柄覆写，供句柄树快照递归展开）。</summary>
    public override Guid? TargetAgentId => _targetAgentId;

    /// <summary>创建 Agent 句柄。</summary>
    /// <param name="delegationId">委托/宿主唯一标识（即句柄 Id）。</param>
    /// <param name="backendSystem">委托后端服务（委托场景注入；根主循环场景省略）。</param>
    internal AgentHandle(string delegationId, IDelegationService? backendSystem = null)
        : base(delegationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(delegationId);
        BackendSystem = backendSystem;
    }

    /// <summary>设置句柄指向的子 Agent Id（后端创建子 Agent 后调用；internal——宿主不能篡改）。</summary>
    internal void SetTargetAgentId(Guid? targetAgentId) => _targetAgentId = targetAgentId;

    // ═══════════════════════════════════════════
    //  归档转发入口（归档调用链：句柄只做转发载体，不自判状态、不写归档元数据）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 归档转发入口覆写——转 TargetAgent 的流程归档入口（AgentFlowModule.ArchiveCurrentStep）。
    /// 经句柄调用链（归档调用链），句柄只做转发载体，不自判状态、不写归档元数据。
    /// </summary>
    public override void Archive(ArchiveWriter writer)
    {
        base.Archive(writer);
        TargetAgent?.AgentFlow?.ArchiveCurrentStep(writer);
    }

    // ═══════════════════════════════════════════
    //  控制信号传达（QB2-a：废除 onAbort/onArchive 回调，收编进句柄）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 请求归档委托（业务方法，QB2）——经后端 System 归档子资源。
    /// 归档是委托特有业务操作，不经句柄控制入口（控制已上移流程模块门户）。
    /// </summary>
    public void RequestArchive() => BackendSystem?.Archive();

    // ═══════════════════════════════════════════
    //  结果呈现（internal——发起者不能直接调用，只能 await ReportTask）
    // ═══════════════════════════════════════════

    /// <summary>由后端 System 调用，设置汇报结果并完成 TCS（完成即销毁句柄，TCS 独立承载）。</summary>
    internal void SetReport(Report report)
    {
        CompleteReport(report, dispose: true);
    }

    /// <summary>
    /// 只完成 TCS、不销毁句柄——超时兜底场景专用。
    /// 超时兜底时子 agent 可能仍有未销毁的 agent 子句柄（孙委托未收敛），
    /// SetReport 的"完成即销毁"会撞上"先子后父不变量"检测（HandleTreeDictionary.RemoveChild fail-fast）抛异常。
    /// 句柄销毁交由流程退出（Cancel LinkedCts → RunAsync finally 的 DisposeInternal）自然完成。
    /// </summary>
    internal void CompleteReportWithoutDispose(Report report)
    {
        CompleteReport(report, dispose: false);
    }

    private void CompleteReport(Report report, bool dispose)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (_reportTcs.TrySetResult(report))
        {
            NotifyParentChildReport();
            if (dispose)
                DisposeInternal();
        }
    }

    /// <summary>
    /// 汇报完成后通知父 agent 流程模块（推模式 OnChildReport，阶段 5）——
    /// 经子 agent（TargetAgent）的 DelegationModule.ParentAgentId → AgentRegistry 反查父 agent，调其 OnChildReport。
    /// 不依赖句柄树：子 agent 流程退出时句柄已被 AgentFlowModule.RunAsync finally 销毁（Manager=null），
    /// 句柄树反查会落空。根句柄/主 agent（TargetAgent 无 DelegationModule）不通知（主 agent 不向任何人汇报）。
    /// </summary>
    private void NotifyParentChildReport()
    {
        var parentId = TargetAgent?.GetModule<DelegationModule>()?.ParentAgentId ?? Guid.Empty;
        if (parentId == Guid.Empty)
            return;
        AgentRegistry.Get(parentId)?.AgentFlow?.OnChildReport();
    }

    /// <summary>
    /// 记录空闲态归档元数据——正常汇报完成时写空闲态元数据。
    /// 元数据写 AT 的 <see cref="ArchiveManager"/>（I6：与句柄树字典同构）；保留已有
    /// ParentHandleId/Purpose/DelegationTypeId/ChildArchiveId；恢复依据由 StepId 承载。
    /// （服务类委托汇报完成已经 <c>SubAgentDelegationService.RecordHandleMetadata</c> 写入同等语义元数据，
    /// 本方法保留为句柄自身 API 完整性，供模块类/其他句柄场景调用。）
    /// </summary>
    internal void RecordIdleArchive()
    {
        var archiveManager = Manager?.ArchiveManager;
        if (archiveManager is null)
            return;

        var existing = archiveManager.Find(HandleId);
        archiveManager.Register(new AgentArchiveMetadata
        {
            HandleId = HandleId,
            ParentHandleId = existing?.ParentHandleId ?? Manager?.Handles.GetParent(this)?.HandleId,
            TargetAgentId = TargetAgentId,
            Intent = existing?.Intent ?? ArchiveIntent.StopTerminate,
            PendingUserInput = existing?.PendingUserInput,
            ConversationBoundary = existing?.ConversationBoundary ?? 0,
            Purpose = existing?.Purpose,
            DelegationTypeId = existing?.DelegationTypeId,
            ChildArchiveId = existing?.ChildArchiveId,
            Reports = existing?.Reports ?? new(),
        });
    }

    /// <summary>由后端 System 调用，以异常完成 TCS（完成即销毁句柄）。</summary>
    internal void SetException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (_reportTcs.TrySetException(exception))
            DisposeInternal();
    }

    // ═══════════════════════════════════════════
    //  读档（R9：句柄统一读档入口——去中心化递归读档）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 读档（R9 句柄统一读档入口，激活 + 续跑 + 递归）。去中心化：每个 agent 句柄自包含
    /// "激活自己 + 递归子句柄"，父句柄调子句柄 <see cref="Restore"/> 隐式递归（无显式编排）。
    /// 激活/续跑分离（Q4a/Q5a）：
    ///   - 子句柄（<see cref="BackendSystem"/> 非 null）：await 后端服务 RestoreAsync 激活（服务读档子 agent + 恢复执行）。
    ///   - 根句柄（BackendSystem null）：不激活（宿主 Initialize+RunAsync 完成），仅 meta 非空时续跑分流
    ///     （经 RestoreFlowState 按 StepId 映射恢复入口）。
    /// recursive=true 时经 AT 的归档管理器元数据递归恢复子句柄（句柄不再自行递归，S16）。
    /// </summary>
    /// <param name="recursive">是否递归读档子资源（根句柄递归起点传 true；单 agent 激活传 false）。</param>
    /// <param name="meta">归档元数据——根句柄续跑分流依据（宿主传入）；子句柄由父句柄从归档管理器枚举取得。</param>
    public virtual async Task Restore(bool recursive, AgentArchiveMetadata? meta = null)
    {
        // 子句柄：经委托后端服务 RestoreAsync 激活（读档子 agent + 恢复执行）
        if (BackendSystem is not null)
        {
            await BackendSystem.RestoreAsync(this, meta).ConfigureAwait(false);
            return;
        }

        // 根句柄：递归子句柄（经 AT 归档管理器元数据重建句柄树，句柄不再自行递归）
        if (recursive)
        {
            await RestoreChildrenAsync().ConfigureAwait(false);
        }

        // 读档恢复闭环（RestoreFlowState）：激活列表重跑先于 RunAsync + 恢复入口注入。
        await RestoreFlowState(meta).ConfigureAwait(false);
    }

    /// <summary>
    /// 读档恢复闭环（I8-a，替代旧 ArchiveState 续跑分流）——按元数据步骤位置映射恢复入口，
    /// 先激活列表重跑（tool 重建 + 子 agent 已由 RestoreChildrenAsync 重建），再经执行者注入初始步骤。
    /// 恢复入口映射（Q20-a）：WaitInput→WaitInput；BuildContext/Request/Parse→BuildContext；WaitHandles→WaitHandles；PausedStep→预创建 PausedStep。
    /// </summary>
    private async Task RestoreFlowState(AgentArchiveMetadata? meta)
    {
        var agent = TargetAgent;
        var flow = agent?.AgentFlow;
        if (agent is null || flow is null || meta is null)
            return;

        // 激活列表 tool 侧重跑（先于 RunAsync 启动）
        RerunPendingTools();

        var stepId = string.IsNullOrEmpty(meta.StepId) ? StepIds.WaitInput : meta.StepId;
        if (stepId == StepIds.PausedStep)
        {
            // PausedStep 快照：还原挂起区 + 预创建 PausedStep（读档后仍暂停，等待用户恢复）
            var suspendedId = flow.SuspendedStepId ?? StepIds.WaitInput;
            flow.FlowSystem!.SetInitialStep(new PausedStep(agent, suspendedId));
        }
        else
        {
            flow.FlowSystem!.SetInitialStep(MapRestoreEntry(stepId));
        }
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static string MapRestoreEntry(string stepId) => stepId switch
    {
        StepIds.WaitInput => StepIds.WaitInput,
        StepIds.BuildContext => StepIds.BuildContext,
        StepIds.Request => StepIds.BuildContext,
        StepIds.Parse => StepIds.BuildContext,
        StepIds.WaitHandles => StepIds.WaitHandles,
        _ => StepIds.WaitInput,
    };

    /// <summary>激活列表 tool 侧重跑——从 ToolRegistryModule 未完成 tool 元数据重建句柄 + 登记活跃名单 + 触发执行（fire-and-forget）。</summary>
    private void RerunPendingTools()
    {
        var agent = TargetAgent;
        var toolRegistry = agent?.ToolRegistry;
        var flow = agent?.AgentFlow;
        if (agent is null || toolRegistry is null || flow is null)
            return;

        foreach (var meta in toolRegistry.GetToolArchives())
        {
            var handle = toolRegistry.RestoreToolHandle(meta, agent);
            if (handle is null)
                continue;
            flow.RegisterActiveToolHandle(handle);
            if (handle.Layer is { } layerId)
                toolRegistry.ExecutionSystem?.ExecuteLayer(layerId, agent);
        }
        toolRegistry.ClearToolArchives();
    }

    /// <summary>
    /// 递归恢复子句柄（S16）——经 AT 的归档管理器元数据（父句柄 Id = 本句柄 Id）重建子句柄 + 服务，
    /// 逐层递归（句柄不再经句柄管理器枚举）。已完成汇报的子句柄恢复时服务直接 SetReport（不启动执行）。
    /// </summary>
    private async Task RestoreChildrenAsync()
    {
        var archiveManager = Manager?.ArchiveManager;
        if (archiveManager is null || TargetAgent is null)
            return;

        foreach (var childMeta in archiveManager.GetChildren(HandleId))
        {
            if (string.IsNullOrEmpty(childMeta.ChildArchiveId))
                continue;

            var def = DelegationTypeRegistry.Get(childMeta.DelegationTypeId ?? "");
            if (def is null)
                continue;

            var backendDef = BackendDefinitionRegistry.Get(def.BackendDefinitionId);
            var backendConfig = BackendConfigResolver.Resolve(def.BackendDefinitionId, def.BackendConfigJson);
            var request = new DelegationRequest { DelegationJson = "", UseGrill = false };
            var service = backendDef?.CreateDelegationService(TargetAgent, childMeta.HandleId, def.TypeId, backendConfig, request);
            if (service is null)
                continue;

            if (service is SubAgentDelegationService sub)
                sub.ChildAgentId = childMeta.TargetAgentId ?? Guid.Empty;

            var childHandle = Manager!.CreateAgentHandle(this, childMeta.HandleId, service);
            service.SetHandle(childHandle);
            childHandle.SetTargetAgentId(childMeta.TargetAgentId);

            await childHandle.Restore(true, childMeta).ConfigureAwait(false);
        }
    }

}
