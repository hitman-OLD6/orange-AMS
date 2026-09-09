using System.Text;

using Orange.Ams.Context;
using Orange.Ams.Editing;
using Orange.Ams.Serialization;

namespace Orange.Ams;

/// <summary>
/// 计划文档模块--普通模块，IContextContributor（末尾注入优先度 250）。
/// 持有计划全文 PlanText，经 Build() 注入到上下文 "plan" section。
/// 由 UpdatePlan 工具写入，计划全文存在模块内不依赖工作区文件系统。
/// 末尾注入保护上下文缓存命中率。
/// 实现 IExternallyEditable：计划全文可被外部编辑（面向用户）。
/// </summary>
[ContextContributor(250)]
public sealed class PlanDocumentModule : ModuleBase, IContextContributor, IExternallyEditable
{
    /// <summary>计划文本（默认空字符串）。</summary>
    public string PlanText { get; private set; } = "";

    /// <summary>运行时构造（注入用）。</summary>
    public PlanDocumentModule() { }

    /// <summary>写入计划内容。</summary>
    public void SetPlan(string content)
    {
        PlanText = content ?? "";
    }

    /// <summary>读取计划内容。</summary>
    public string GetPlan() => PlanText;

    /// <summary>
    /// 构建上下文：PlanText 非空时向 "plan" section 注入计划内容。
    /// PlanText 为空时不贡献。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        if (string.IsNullOrEmpty(PlanText))
            return operations;

        var buildId = Guid.NewGuid().ToString();
        var sb = new StringBuilder();
        sb.AppendLine("## 当前计划");
        sb.AppendLine(PlanText);

        var fragment = new Fragment(buildId + "#f0", sb.ToString());
        var message = new Message(buildId + "#plan", AuthorRole.User, new[] { fragment });
        message.Tags.Add("plan-document");
        message.Owner = this;
        var entry = new SingleMessageEntry(buildId + "#plan-entry", message);
        operations.Add(new InjectOperation("plan", entry));
        return operations;
    }

    // ═══════════════════════════════════════════
    //  存档/读档
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        writer.Write("planText", PlanText);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        PlanText = reader.ReadString("planText");
    }

    // ===== IExternallyEditable（外部编辑，面向用户）=====

    /// <inheritdoc />
    public EditSnapshotWriter WriteSnapshot()
    {
        var w = new EditSnapshotWriter();
        w.WriteType("PlanDocumentModule");
        w.Write("planText", PlanText);
        return w;
    }

    /// <inheritdoc />
    public void ApplySnapshot(EditSnapshotReader reader)
    {
        PlanText = reader.Read<string>("planText");
    }
}
