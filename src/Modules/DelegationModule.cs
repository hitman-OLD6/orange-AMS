using System.Text;
using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Editing;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 委托模块——子 Agent 侧普通模块，委托运行时数据容器。
/// 持有委托类型标识（DelegationTypeId）、格式化后的委托任务描述（FormattedDelegation）、
/// 子 Agent 终止开关（LinkedCts）、父委托管理模块引用（ParentDelegationHandler，运行时对象，存档降级为 parentAgentId）。
/// 实现 IContextContributor（→ "goal" section，贡献委托内容 + 汇报要求）。
/// 实现 IToolVisibilityContributor：DelegationModule 存在即被委托子 Agent，贡献 {GetReportSchema} 可见性。
/// 归档序列化：持久化 parentAgentId + delegationTypeId + FormattedDelegation + LinkedCts 取消状态。
/// </summary>
[ContextContributor(120)]
public sealed class DelegationModule : ModuleBase, IContextContributor, IToolVisibilityContributor, IExternallyEditable
{
    /// <summary>格式化后的委托任务描述（自然语言 + delegationJson）。</summary>
    public string FormattedDelegation { get; private set; }

    /// <summary>子 Agent 终止开关。SubmitReport 调用 Cancel() 终止子 Agent。</summary>
    public CancellationTokenSource LinkedCts { get; private set; }

    /// <summary>父 Agent 的 Id（从 ParentDelegationHandler.Owner.Id 获取，读档时从存档恢复）。</summary>
    public Guid ParentAgentId => ParentDelegationHandler?.Owner?.Id ?? _storedParentAgentId;

    private Guid _storedParentAgentId;

    /// <summary>委托类型 TypeId（用于查询可用汇报类型）。</summary>
    public string DelegationTypeId { get; private set; }

    /// <summary>
    /// 是否处于展示模式。true 时 Build() 仅注入 FormattedDelegation（剥离汇报要求），
    /// GetVisibleTools() 返回空集，ReadArchive 不重建 ParentDelegationHandler。
    /// 由深拷贝（GrillBackendSystem）和查看看档（LoadForView）设置。不持久化。
    /// </summary>
    public bool IsDisplayMode { get; set; }

    /// <summary>
    /// 父委托管理模块引用（internal，运行时对象，存档降级为 parentAgentId）。
    /// SubmitReport 经此引用查找父侧 DelegationBackendModule。
    /// </summary>
    internal DelegationHandlerModule? ParentDelegationHandler { get; private set; }

    /// <summary>
    /// 创建委托模块（运行时——通过 DelegationHandlerModule 引用）。
    /// </summary>
    internal DelegationModule(
        DelegationHandlerModule parentHandler,
        string delegationTypeId,
        string formattedDelegation,
        CancellationTokenSource linkedCts)
    {
        ParentDelegationHandler = parentHandler ?? throw new ArgumentNullException(nameof(parentHandler));
        _storedParentAgentId = parentHandler.Owner!.Id;
        DelegationTypeId = delegationTypeId ?? throw new ArgumentNullException(nameof(delegationTypeId));
        FormattedDelegation = formattedDelegation ?? throw new ArgumentNullException(nameof(formattedDelegation));
        LinkedCts = linkedCts ?? throw new ArgumentNullException(nameof(linkedCts));
    }

    /// <summary>读档用无参构造（反射创建空壳）。</summary>
    internal DelegationModule()
    {
        FormattedDelegation = "";
        DelegationTypeId = "";
        LinkedCts = new CancellationTokenSource();
    }

    /// <summary>设置父委托管理模块引用（读档重建时调用）。</summary>
    internal void SetParentDelegationHandler(DelegationHandlerModule handler)
    {
        ParentDelegationHandler = handler;
        _storedParentAgentId = handler.Owner!.Id;
    }

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        writer.Write("parentAgentId", ParentAgentId);
        writer.Write("delegationTypeId", DelegationTypeId);
        writer.Write("formattedDelegation", FormattedDelegation);
        writer.Write("runtime", new JsonObject
        {
            ["isLinkedCtsCanceled"] = LinkedCts.IsCancellationRequested,
        });
    }

    /// <summary>替换 LinkedCts（读档恢复委托时调用：链接父 ct + 供 SubmitReport 取消）。</summary>
    internal void ReplaceLinkedCts(CancellationTokenSource newCts)
    {
        ArgumentNullException.ThrowIfNull(newCts);
        LinkedCts.Dispose();
        LinkedCts = newCts;
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        _storedParentAgentId = reader.ReadGuid("parentAgentId");
        DelegationTypeId = reader.ReadString("delegationTypeId");
        FormattedDelegation = reader.ReadString("formattedDelegation");

        // 展示模式：跳过 ParentDelegationHandler 重建（不连接运行时服务）
        if (!IsDisplayMode)
        {
            // 尝试从 AgentRegistry 重建 ParentDelegationHandler 引用
            var parentAgent = AgentRegistry.Get(_storedParentAgentId);
            if (parentAgent?.DelegationHandler is { } handler)
                ParentDelegationHandler = handler;
        }

        // 重建 LinkedCts：根据存档取消状态
        LinkedCts.Dispose();
        LinkedCts = new CancellationTokenSource();
        if (reader.ReadReader("runtime") is { } rt && rt.ReadBool("isLinkedCtsCanceled"))
            LinkedCts.Cancel();
    }

    /// <summary>
    /// 构建上下文：向 "goal" section 注入委托内容 + 动态汇报列表。
    /// 展示模式下仅注入 FormattedDelegation（剥离汇报要求）。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        var buildId = Guid.NewGuid().ToString();
        var sb = new StringBuilder();
        // R3：反思模式下委托块整体包装（====== 隔断 + XML 风格），与提示词片段/反思对象/skill 隔离
        sb.Append(Owner?.Config?.ReflectionMode == true
            ? ReflectionWrapping.Wrap("delegation", new Dictionary<string, string>
            {
                ["id"] = DelegationTypeId,
            }, FormattedDelegation)
            : FormattedDelegation);

        // 展示模式：仅注入委托内容，不注入汇报要求
        if (IsDisplayMode)
        {
            var displayFragment = new Fragment(buildId + "#f0", sb.ToString());
            var displayMessage = new Message(buildId + "#goal", AuthorRole.User, new[] { displayFragment });
            displayMessage.Tags.Add("delegation-goal");
            displayMessage.Owner = this;
            var displayEntry = new SingleMessageEntry(buildId + "#goal-entry", displayMessage);
            operations.Add(new InjectOperation("goal", displayEntry));
            return operations;
        }

        sb.AppendLine();
        sb.AppendLine("## 汇报要求");
        sb.AppendLine("任务完成后**必须**调用 SubmitReport 工具提交汇报，如实反映任务完成状态。");
        sb.AppendLine();
        sb.AppendLine("参数说明：");
        sb.AppendLine("- reportTypeId：汇报结果分类，**必须如实反映任务完成状态**。");
        sb.AppendLine("  任务成功完成 → 选对应的成功汇报类型；执行失败 → 选 Failure；不可行 → 选 Impossible；能力不足 → 选 CapabilityGap。");
        sb.AppendLine("- reportJson：按汇报 Schema 填写的详细 JSON。注意 reportJson 内容（如 status 字段，若 schema 含此字段）必须与 reportTypeId 一致。");
        sb.AppendLine();
        sb.AppendLine("可用汇报类型：");

        // 动态查询当前委托类型的可用汇报
        var def = DelegationTypeRegistry.Get(DelegationTypeId);
        if (def is not null)
        {
            var reportTypeIds = new HashSet<string>(def.ReportDefinitionIds ?? []);
            var visibleReports = ReportDefinitionRegistry.GetVisible(reportTypeIds);
            foreach (var report in visibleReports)
            {
                sb.AppendLine($"- {report.TypeId}：{report.Description}");
            }
            sb.AppendLine();
            sb.AppendLine("调用 GetReportSchema 工具（参数 reportTypeId）查看对应汇报的 Schema 详情。");
            sb.AppendLine("从上述列表中选择最匹配的汇报类型提交。");
        }
        else
        {
            sb.AppendLine("（委托类型未注册，无法列出汇报类型）");
        }

        var fragment = new Fragment(buildId + "#f0", sb.ToString());
        var message = new Message(buildId + "#goal", AuthorRole.User, new[] { fragment });
        message.Tags.Add("delegation-goal");
        message.Owner = this;
        var entry = new SingleMessageEntry(buildId + "#goal-entry", message);
        operations.Add(new InjectOperation("goal", entry));
        return operations;
    }

    // ===== 工具可见性贡献 =====

    /// <summary>
    /// 贡献工具可见性：DelegationModule 存在即被委托子 Agent，贡献 {GetReportSchema}。
    /// GetReportSchema 是委托协议工具，非 Role 业务工具，由 DelegationModule active 贡献。
    /// 白名单叠加模型下非空集=叠加。
    /// 展示模式返回空集（不贡献工具可见性）。
    /// </summary>
    public IReadOnlyCollection<string> GetVisibleTools()
    {
        if (IsDisplayMode)
            return Array.Empty<string>();

        return new[] { "GetReportSchema" };
    }

    // ===== IExternallyEditable（外部编辑，R7）=====

    /// <inheritdoc />
    /// <remarks>仅暴露 FormattedDelegation 可编辑。DelegationTypeId/ParentAgentId/LinkedCts 不入快照（不可编辑）。</remarks>
    public EditSnapshotWriter WriteSnapshot()
    {
        var w = new EditSnapshotWriter();
        w.WriteType("DelegationModule");
        w.Write("formattedDelegation", FormattedDelegation);
        return w;
    }

    /// <inheritdoc />
    public void ApplySnapshot(EditSnapshotReader reader)
    {
        FormattedDelegation = reader.Read<string>("formattedDelegation");
    }

    /// <summary>销毁回调：释放 LinkedCts。</summary>
    protected internal override void OnDestroy()
    {
        LinkedCts.Dispose();
    }
}
