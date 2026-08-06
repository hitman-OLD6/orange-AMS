using System.Text;

using Orange.Ams.Context;
using Orange.Ams.Editing;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 委托后端模块基类——第五分类模块，abstract 基类。
/// 承担执行状态+汇报数据+IContextContributor(delegation section)+IToolVisibilityContributor(唤醒门控)全职责，
/// 合并原 ReportModule 职责。子类继承并实现特有字段（如 SubAgentBackendModule 持 ChildAgentId/LinkedCts）。
/// </summary>
[ContextContributor(130)]
public abstract class DelegationBackendModule : BackendModuleBase, IContextContributor, IToolVisibilityContributor, IExternallyEditable
{
    /// <summary>
    /// 失败汇报类型集合（R1）——命中时 Build() 注入失败分析提示（archive_reader.py 用法）。
    /// 通用汇报常驻：Failure/Impossible/CapabilityGap；UserInterrupted 由 SubAgentBackendSystem 额外生成。
    /// </summary>
    private static readonly HashSet<string> FailureReportTypes = new(StringComparer.Ordinal)
    {
        "Failure", "UserInterrupted", "Impossible", "CapabilityGap"
    };

    /// <summary>委托唯一标识。</summary>
    public string DelegationId { get; protected set; }

    /// <summary>委托类型 TypeId。</summary>
    public string DelegationTypeId { get; protected set; }

    /// <summary>原始委托 JSON 内容（供后端 System 格式化委托）。</summary>
    public string DelegationJson { get; set; }

    /// <summary>汇报类型标识（WriteReport 写入前为 null）。</summary>
    public string? ReportTypeId { get; protected set; }

    /// <summary>汇报 JSON（WriteReport 写入前为 null）。</summary>
    public string? ReportJson { get; protected set; }

    /// <summary>是否已收到汇报。</summary>
    public bool HasReport { get; protected set; }

    /// <summary>
    /// 汇报内容是否已被压缩删除。
    /// true 时 Build() 只注入元信息标记（委托类型 + 汇报类型 + "已压缩"标记），不注入 ReportJson 原文。
    /// ReportJson 数据保留不清空（归档完整可恢复）。唤醒时 ResetForReactivate 重置为 false。
    /// </summary>
    public bool IsReportContentDeleted { get; private set; }

    /// <summary>子 Agent 归档 ID（完整存档 ID，归档后写入；唤醒重置时置 null）。</summary>
    public string? ChildArchiveId { get; protected set; }

    /// <summary>
    /// 委托 layer 标识（ADR 0027）——父侧阻塞执行表中该委托所属的 layer。
    /// 建立委托 layer ↔ 后端模块关联，供读档恢复编排。
    /// </summary>
    public string? LayerId { get; internal set; }

    /// <summary>
    /// 发起委托的工具调用 ID（SubmitDelegation/LoadAgentArchive）。
    /// 用于 Build() 时在 conversation section 中定位对应的工具调用记录，将汇报注入到其后。
    /// null 时回退到 delegation section 注入。不持久化（读档后回退）。
    /// </summary>
    public string? ToolCallId { get; internal set; }

    /// <summary>委托句柄（运行时对象，不存档——读档时重建）。internal set 供工厂/后端 System 设置。</summary>
    internal DelegationHandle? Handle { get; set; }

    /// <summary>
    /// 归档瞬态：子 agent 存档的相对路径。由 ArchiveSystem.Archive() 在调 BackendSystem.Archive() 前设置，调用后重置为 null。
    /// 不持久化（仅运行时传递）。
    /// </summary>
    public string? ArchiveRelativePath { get; set; }

    /// <summary>
    /// 归档瞬态：子 agent 归档原因覆盖。主 agent 自动存档（ArchiveReason.AutoSave）递归归档子 agent 时，
    /// 由 ArchiveSystem.Archive() 设置，BackendSystem.Archive() 读此值优先于 HasReport 推断，调用后重置为 null。
    /// 不持久化（仅运行时传递）。
    /// </summary>
    public ArchiveReason? ArchiveReasonOverride { get; set; }

    /// <summary>
    /// 是否处于展示模式。true 时模块退化为纯文本容器 + 上下文贡献者：
    /// Build() 正常工作（HasReport 门控），GetVisibleTools() 返回空集，不创建后端 System。
    /// 由深拷贝（GrillBackendSystem）和查看看档（LoadForView）设置。不持久化。
    /// </summary>
    public bool IsDisplayMode { get; set; }

    /// <summary>后端 System 引用（强类型属性，CreateSystems 时设置）。internal——外部不直接操作后端 System。</summary>
    internal IDelegationBackendSystem? BackendSystem => GetSystem<IDelegationBackendSystem>();

    /// <summary>S10：用户取消标记（运行时，不存档）。OnUserCancel() 设为 true，SubAgentBackendSystem catch 块检查此标记区分汇报类型。</summary>
    internal bool IsUserCancelled { get; private set; }

    /// <summary>
    /// S10：用户手动中断虚方法。基类默认：设用户取消标记 + 调 BackendSystem.Abort()。
    /// 子类可覆写扩展。中断后 SubAgentBackendSystem 的 catch 块检查 IsUserCancelled，
    /// true 则构造 "UserInterrupted" 汇报，false 保持 "Failure" 汇报。
    /// </summary>
    public virtual void OnUserCancel()
    {
        IsUserCancelled = true;
        BackendSystem?.Abort();
    }

    /// <summary>
    /// 此后端类型是否支持 grill 模式。默认 false。
    /// 仅 GrillCapableBackendModule 子类返回 true。
    /// GrillBackend 自身返回 false（防 grill 嵌套死锁）。
    /// SubAgentBackendSystem 检查此属性 + IsGrillModeEnabled() 决定是否走 grill 流程。
    /// </summary>
    public virtual bool CanUseGrill => false;

    /// <summary>
    /// 本次委托是否使用 grill 对齐流程。默认 false。
    /// 由 SubmitDelegation 工具的 useGrill 参数设置，经 CreateBackend 链传递。
    /// taskGrillMode=true && UseGrill=true 时走 grill 对齐流程（GrillAlignerRole -> 对齐 -> 切业务 Role）。
    /// taskGrillMode=true && UseGrill=false 时仅注册 KB 基础设施，不走对齐流程。
    /// 归档持久化，唤醒时不重置。
    /// </summary>
    public bool UseGrill { get; set; }

    /// <summary>
    /// grill 绑定 ID（taskGrillEnabled 时生成，用于文档绑定）。
    /// null = 非 grill 任务。归档持久化。
    /// useGrill=true 时传给 GrillDelegationModule.DelegationBindingId。
    /// </summary>
    public string? GrillBindingId { get; internal set; }

    /// <summary>
    /// 构造后端模块。
    /// </summary>
    protected DelegationBackendModule(string delegationId, string delegationTypeId, string? layerId = null)
    {
        DelegationId = delegationId ?? throw new ArgumentNullException(nameof(delegationId));
        DelegationTypeId = delegationTypeId ?? throw new ArgumentNullException(nameof(delegationTypeId));
        LayerId = layerId;
        DelegationJson = "";
    }

    /// <summary>读档用无参构造（反射创建空壳）。</summary>
    protected DelegationBackendModule()
    {
        DelegationId = "";
        DelegationTypeId = "";
        DelegationJson = "";
    }

    // ═══════════════════════════════════════════
    //  业务方法
    // ═══════════════════════════════════════════

    /// <summary>写入汇报内容（供 SubmitReport 工具 / 后端 System 调用）。</summary>
    public void WriteReport(string reportTypeId, string reportJson)
    {
        ReportTypeId = reportTypeId ?? throw new ArgumentNullException(nameof(reportTypeId));
        ReportJson = reportJson ?? throw new ArgumentNullException(nameof(reportJson));
        HasReport = true;

        // 汇报事件：所有汇报路径单点触发（含失败汇报 / 唤醒后再次汇报）。
        // 仅子 agent 型委托（ResolveChildAgentId 非空）触发；内部委托（无子 agent）自动排除。
        if (this is GrillCapableBackendModule gc && gc.ResolveChildAgentId() != Guid.Empty)
            DelegationEvents.RaiseReportSubmitted(Owner?.Id ?? Guid.Empty, gc.ResolveChildAgentId());
    }

    /// <summary>
    /// 标记汇报内容已压缩删除（供 DeleteReportContent 工具调用）。
    /// ReportJson 数据保留，仅影响 Build() 注入行为。
    /// </summary>
    internal void MarkReportContentDeleted()
    {
        IsReportContentDeleted = true;
    }

    /// <summary>写入子资源归档 ID（归档后由后端 System 调用）。</summary>
    internal void SetChildArchiveId(string? archiveId)
    {
        ChildArchiveId = archiveId;
    }

    /// <summary>重置汇报状态（唤醒时调用）。</summary>
    internal void ResetForReactivate()
    {
        HasReport = false;
        ReportJson = null;
        ReportTypeId = null;
        ChildArchiveId = null;
        LayerId = null;
        IsUserCancelled = false; // S10：重置用户取消标记
        IsReportContentDeleted = false; // 唤醒后新汇报覆盖，标记复位
    }

    /// <summary>设置句柄（internal，由工厂创建时调用）。</summary>
    internal void SetHandle(DelegationHandle handle)
    {
        Handle = handle;
    }

    // ═══════════════════════════════════════════
    //  上下文贡献
    // ═══════════════════════════════════════════

    /// <summary>
    /// 构建上下文：已收到汇报时向 "delegation" section 注入汇报内容。
    /// HasReport=false 不注入——委托进行中 / 运行时中断归档不向 LLM 暴露。
    /// </summary>
    public virtual ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        if (!HasReport)
            return operations;

        var buildId = Guid.NewGuid().ToString();
        var sb = new StringBuilder();

        if (IsReportContentDeleted)
        {
            // 汇报内容已压缩：只注入元信息标记
            sb.AppendLine("## 委托汇报（已压缩）");
            sb.AppendLine($"委托类型: {DelegationTypeId}");
            sb.AppendLine($"汇报类型: {ReportTypeId}");
            sb.AppendLine("汇报内容: <已压缩，详见硬信息表>");
        }
        else
        {
            sb.AppendLine("## 委托汇报");
            sb.AppendLine($"委托类型: {DelegationTypeId}");
            sb.AppendLine($"汇报类型: {ReportTypeId}");
            sb.AppendLine("汇报内容:");
            sb.AppendLine(ReportJson);
        }

        if (!string.IsNullOrEmpty(ChildArchiveId))
        {
            sb.AppendLine();
            sb.AppendLine($"子 Agent 归档 ID: {ChildArchiveId}");
            sb.AppendLine("（如需让该子 Agent 继续工作，可用 LoadAgentArchive 工具按此归档 ID 唤醒）");

            // 失败汇报追加归档阅读器分析提示：先分析失败模式，再决定是否唤醒
            if (IsFailureReport(ReportTypeId))
                AppendFailureAnalysisHint(sb);
        }

        var fragment = new Fragment(buildId + "#f0", sb.ToString());
        var message = new Message(buildId + "#report", AuthorRole.User, new[] { fragment });
        message.Tags.Add("delegation-report");
        message.Owner = this;
        var entry = new SingleMessageEntry(buildId + "#report-entry", message);

        // 定位注入：尝试在 conversation section 中找到对应的工具调用记录，将汇报注入到其后
        if (TryFindConversationTarget(operations, out var targetBuildId))
        {
            operations.Add(new InsertAfterOperation("conversation", targetBuildId, entry));
        }
        else
        {
            // 回退：无定位目标时注入到 delegation section
            operations.Add(new InjectOperation("delegation", entry));
        }
        return operations;
    }

    /// <summary>判断汇报类型是否属于失败汇报（R1）。null/空 一律 false。</summary>
    private static bool IsFailureReport(string? reportTypeId)
        => !string.IsNullOrEmpty(reportTypeId) && FailureReportTypes.Contains(reportTypeId);

    /// <summary>
    /// 追加失败分析提示（R1）——注入 archive_reader.py CLI 用法与唤醒决策指引。
    /// 仅失败汇报 + ChildArchiveId 非空时由 Build() 调用。
    /// 归档路径精确构造：子 agent 存档嵌套于父 agent 目录下（.ams/archives/{父agentId}/children/{子agentId}/{version}.json）。
    /// </summary>
    private void AppendFailureAnalysisHint(StringBuilder sb)
    {
        // 解析存档 ID（{agentId}#{version}）；非法格式防御性返回
        if (!ArchiveIdFormatter.TryParse(ChildArchiveId!, out var childAgentId, out var version))
            return;

        var parentAgentId = Owner?.Id ?? Guid.Empty;
        var archiveRelPath = parentAgentId == Guid.Empty
            ? $".ams/archives/{childAgentId}/{version}.json"
            : $".ams/archives/{parentAgentId}/children/{childAgentId}/{version}.json";

        sb.AppendLine();
        sb.AppendLine("## 失败汇报分析");
        sb.AppendLine($"该子 Agent 汇报类型为 {ReportTypeId}（失败）。在决定是否唤醒前，先用归档阅读器分析失败原因：");
        sb.AppendLine($"- 归档文件路径：{archiveRelPath}（相对 Workspace 根；.ams 为受保护目录，通用工具不可读，需通过 ExecuteShell 读取）");
        sb.AppendLine("- 第一步（统计与关系 + 条目索引）：python tools/archive_reader.py --file <归档文件>");
        sb.AppendLine("- 第二步（查看具体条目详情）：python tools/archive_reader.py --file <归档文件> --entry N");
        sb.AppendLine("- 分析失败原因后再决策：有可利用进度且失败可修正 → LoadAgentArchive（mode=inject）唤醒同一子 Agent；无进度或方向根本不可行 → 新建委托换方案");
    }

    /// <summary>
    /// 扫描 operations 中的 conversation section InjectOperation，
    /// 查找包含匹配 ToolCallId 的 ParseResultEntry。
    /// </summary>
    private bool TryFindConversationTarget(ContextOperationContainer operations, out string targetBuildId)
    {
        targetBuildId = "";
        if (string.IsNullOrEmpty(ToolCallId))
            return false;

        foreach (var op in operations.Operations)
        {
            if (op is not InjectOperation injectOp || injectOp.Section != "conversation")
                continue;
            if (injectOp.Entry is not ParseResultEntry parseEntry)
                continue;

            foreach (var (call, _) in parseEntry.GetToolRecords())
            {
                if (call.ToolCallId == ToolCallId)
                {
                    targetBuildId = injectOp.Entry.BuildId;
                    return true;
                }
            }
        }

        return false;
    }

    // ═══════════════════════════════════════════
    //  工具可见性贡献（唤醒门控）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 完成汇报归档（HasReport=true 且 ChildArchiveId 非空）时贡献 LoadAgentArchive 可见性，
    /// 供父 Agent 唤醒已归档子 Agent。运行时中断归档（HasReport=false）不贡献。
    /// 唤醒重置后贡献空集（弃权）。
    /// </summary>
    public virtual IReadOnlyCollection<string> GetVisibleTools()
    {
        if (IsDisplayMode)
            return Array.Empty<string>();

        return (HasReport && !string.IsNullOrEmpty(ChildArchiveId))
            ? new[] { "ams_LoadAgentArchive" }
            : Array.Empty<string>();
    }

    // ═══════════════════════════════════════════
    //  存档/读档——基类写通用字段，子类覆写追加执行状态
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        writer.Write("delegationId", DelegationId);
        writer.Write("delegationTypeId", DelegationTypeId);
        writer.Write("delegationJson", DelegationJson);
        writer.Write("hasReport", HasReport);
        writer.Write("reportTypeId", ReportTypeId);
        writer.Write("reportJson", ReportJson);
        writer.Write("childArchiveId", ChildArchiveId);
        writer.Write("layerId", LayerId);
        writer.Write("useGrill", UseGrill);
        writer.Write("isReportContentDeleted", IsReportContentDeleted);
        if (GrillBindingId is not null)
            writer.Write("grillBindingId", GrillBindingId);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        DelegationId = reader.ReadString("delegationId");
        DelegationTypeId = reader.ReadString("delegationTypeId");
        DelegationJson = reader.ReadString("delegationJson");
        HasReport = reader.ReadBool("hasReport");
        ReportTypeId = reader.ReadNullableString("reportTypeId");
        ReportJson = reader.ReadNullableString("reportJson");
        ChildArchiveId = reader.ReadNullableString("childArchiveId");
        LayerId = reader.ReadNullableString("layerId");
        UseGrill = reader.ReadBool("useGrill");
        IsReportContentDeleted = reader.ReadBool("isReportContentDeleted");
        GrillBindingId = reader.ReadNullableString("grillBindingId");
    }

    // ═══════════════════════════════════════════
    //  IExternallyEditable（外部编辑，R7）
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    /// <remarks>
    /// 暴露 DelegationJson/ReportTypeId/ReportJson 可编辑。
    /// DelegationId/DelegationTypeId/HasReport/ChildArchiveId/LayerId 不入快照（不可编辑）。
    /// ReportTypeId/ReportJson 为 null 时写空字符串（快照统一为 string），ApplySnapshot 时空字符串转回 null。
    /// </remarks>
    public EditSnapshotWriter WriteSnapshot()
    {
        var w = new EditSnapshotWriter();
        w.WriteType("DelegationBackendModule");
        w.Write("delegationJson", DelegationJson);
        w.Write("reportTypeId", ReportTypeId ?? "");
        w.Write("reportJson", ReportJson ?? "");
        return w;
    }

    /// <inheritdoc />
    public void ApplySnapshot(EditSnapshotReader reader)
    {
        DelegationJson = reader.Read<string>("delegationJson");
        ReportTypeId = reader.Read<string>("reportTypeId");
        ReportJson = reader.Read<string>("reportJson");
        // 空字符串转 null（保持 null 语义）
        if (string.IsNullOrEmpty(ReportTypeId)) ReportTypeId = null;
        if (string.IsNullOrEmpty(ReportJson)) ReportJson = null;
    }

    /// <inheritdoc />
    protected internal override void OnDestroy()
    {
        // 子类覆写追加清理逻辑
    }
}
