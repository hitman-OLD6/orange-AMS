using System.Text;

using Orange.Ams.Context;
using Orange.Ams.Definitions;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 内部委托上下文模块--被委托侧数据容器（普通模块）。
/// 持格式化委托内容 + 后端模块引用（运行时对象）。贡献 goal section（委托内容 + 汇报要求）+ SubmitReport 工具可见性。
/// 与 DelegationModule 对称（DelegationModule 用于子 Agent 场景，本模块用于同 Agent 内 role 切换场景）。
/// 后端模块引用为运行时对象不存档，读档时由 InternalDelegationBackendSystem.RestoreAsync 经 _storedDelegationId 重建。
/// </summary>
[ContextContributor(120)]
public sealed class InternalDelegationContextModule : ModuleBase, IContextContributor, IToolVisibilityContributor
{
    /// <summary>格式化后的委托任务描述。</summary>
    public string FormattedDelegation { get; private set; }

    /// <summary>后端模块引用（运行时对象，不存档；读档时经 _storedDelegationId 重建）。</summary>
    public InternalDelegationBackendModule? BackendModule { get; private set; }

    /// <summary>委托类型 TypeId（供 Build 查询汇报列表；存档用）。</summary>
    public string DelegationTypeId { get; private set; }

    /// <summary>存档降级用的委托标识（BackendModule 为运行时对象）。</summary>
    private string _storedDelegationId;

    /// <summary>运行时构造（ExecuteAsync 创建）。</summary>
    internal InternalDelegationContextModule(string formattedDelegation, InternalDelegationBackendModule backendModule)
    {
        FormattedDelegation = formattedDelegation ?? throw new ArgumentNullException(nameof(formattedDelegation));
        BackendModule = backendModule ?? throw new ArgumentNullException(nameof(backendModule));
        DelegationTypeId = backendModule.DelegationTypeId;
        _storedDelegationId = backendModule.DelegationId;
    }

    /// <summary>读档用无参构造（反射创建空壳）。</summary>
    internal InternalDelegationContextModule()
    {
        FormattedDelegation = "";
        DelegationTypeId = "";
        _storedDelegationId = "";
    }

    /// <summary>存档用委托标识（供 RestoreAsync 定位后端模块重建引用）。</summary>
    internal string StoredDelegationId => _storedDelegationId;

    /// <summary>读档重建时设置后端模块引用。</summary>
    internal void SetBackendModule(InternalDelegationBackendModule backendModule)
    {
        BackendModule = backendModule ?? throw new ArgumentNullException(nameof(backendModule));
        _storedDelegationId = backendModule.DelegationId;
    }

    /// <summary>
    /// 构建上下文：向 "goal" section 注入委托内容 + 动态汇报列表。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        var buildId = Guid.NewGuid().ToString();
        var sb = new StringBuilder();
        sb.Append(FormattedDelegation);
        sb.AppendLine();
        sb.AppendLine("## 汇报要求");
        sb.AppendLine("任务完成后必须调用 ams_SubmitReport 工具提交汇报。参数说明：");
        sb.AppendLine("- reportTypeId：汇报结果分类，**必须如实反映任务完成状态**。");
        sb.AppendLine("  任务成功完成 -> 选对应的成功汇报类型；执行失败 -> 选 Failure；不可行 -> 选 Impossible；能力不足 -> 选 CapabilityGap。");
        sb.AppendLine("- reportJson：按汇报 Schema 填写的详细 JSON。");
        sb.AppendLine();
        sb.AppendLine("可用汇报类型：");

        var def = DelegationTypeRegistry.Get(DelegationTypeId);
        if (def is not null)
        {
            var reportTypeIds = new HashSet<string>(def.ReportDefinitionIds ?? []);
            var visibleReports = ReportDefinitionRegistry.GetVisible(reportTypeIds);
            foreach (var report in visibleReports)
            {
                sb.AppendLine($"- {report.TypeId}：{report.Description}");
                sb.AppendLine($"  Schema: {SchemaNotationRenderer.Render(report)}");
            }
            sb.AppendLine();
            sb.AppendLine("字段描述末尾的 * 表示必填字段。Schema 采用中间态格式：每个字段为 [类型, 描述] 数组，enum 第三元素为值列表，array 第三元素为元素类型或子字段对象。");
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

    /// <summary>贡献工具可见性：被委托 role 可见 SubmitReport（提交汇报工具）。</summary>
    public IReadOnlyCollection<string> GetVisibleTools()
    {
        return new[] { "ams_SubmitReport" };
    }

    // ═══════════════════════════════════════════
    //  存档/读档--持久化 _storedDelegationId + DelegationTypeId + FormattedDelegation
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        writer.Write("storedDelegationId", _storedDelegationId);
        writer.Write("delegationTypeId", DelegationTypeId);
        writer.Write("formattedDelegation", FormattedDelegation);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        _storedDelegationId = reader.ReadString("storedDelegationId");
        DelegationTypeId = reader.ReadString("delegationTypeId");
        FormattedDelegation = reader.ReadString("formattedDelegation");
    }
}
