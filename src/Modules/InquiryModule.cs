using System.Text;
using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Serialization;

namespace Orange.Ams;

/// <summary>
/// 询问模块——临时 Agent 侧普通模块，承载询问内容展示给 AnswererRole。
/// 维护询问条目列表（追加模式），解答通过 ReplyInquiry 工具记录在子 Agent AnswerModule。
/// 实现 IContextContributor（→ "inquiry" section，注入询问内容 + 解答要求）。
/// 归档序列化：持久化 inquiries + delegationId + childArchiveId（深拷贝用，临时 Agent 本身不归档）。
/// 注册：HandleInquirySignalAsync 创建临时 Agent 时注册。
/// </summary>
[ContextContributor(125)]
public sealed class InquiryModule : ModuleBase, IContextContributor
{
    /// <summary>询问条目——询问内容 + 询问 Schema + 解答 Schema。</summary>
    public sealed record InquiryEntry(string InquiryId, string InquiryJson, string InquirySchema, string AnswerSchema);

    private readonly List<InquiryEntry> _inquiries = new();

    /// <summary>委托 ID（关联父侧 ReportModule）。</summary>
    public string DelegationId { get; private set; }

    /// <summary>子 Agent 归档 ID（关联子 Agent AnswerModule）。</summary>
    public string? ChildArchiveId { get; private set; }

    /// <summary>公开无参构造（深拷贝反射 + 运行时按需 new）。</summary>
    public InquiryModule()
    {
        DelegationId = "";
    }

    /// <summary>运行时构造。</summary>
    public InquiryModule(string delegationId)
    {
        DelegationId = delegationId ?? throw new ArgumentNullException(nameof(delegationId));
    }

    /// <summary>追加询问。返回新条目。</summary>
    public InquiryEntry AppendInquiry(string inquiryId, string inquiryJson, string inquirySchema, string answerSchema)
    {
        ArgumentNullException.ThrowIfNull(inquiryId);
        ArgumentNullException.ThrowIfNull(inquiryJson);
        var entry = new InquiryEntry(inquiryId, inquiryJson, inquirySchema, answerSchema);
        _inquiries.Add(entry);
        return entry;
    }

    /// <summary>获取当前待解答询问（最后一条）。</summary>
    public InquiryEntry? GetCurrentInquiry() => _inquiries.Count > 0 ? _inquiries[^1] : null;

    /// <summary>获取所有询问（快照）。</summary>
    public IReadOnlyList<InquiryEntry> GetInquiries() => _inquiries.AsReadOnly();

    /// <summary>写入子 Agent 归档 ID。</summary>
    internal void SetChildArchiveId(string? archiveId) => ChildArchiveId = archiveId;

    /// <summary>
    /// 构建上下文：向 "inquiry" section 注入询问内容 + 解答要求。
    /// 历史询问标记已解答，当前待解答询问完整展示 + 解答要求 + 代码阅读引导。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        if (_inquiries.Count == 0)
            return operations;

        var buildId = Guid.NewGuid().ToString();
        var sb = new StringBuilder();
        sb.AppendLine("## 询问任务");
        sb.AppendLine("你需要解答以下询问。这是被委托子 Agent 遇到歧义时提出的澄清请求。");
        sb.AppendLine();

        for (int i = 0; i < _inquiries.Count; i++)
        {
            var q = _inquiries[i];
            var isCurrent = (i == _inquiries.Count - 1);
            sb.AppendLine($"### 第 {i + 1} 轮询问" + (isCurrent ? "（当前待解答）" : "（已解答）"));
            sb.AppendLine("询问内容:");
            sb.AppendLine("```json");
            sb.AppendLine(q.InquiryJson);
            sb.AppendLine("```");
            if (isCurrent)
            {
                sb.AppendLine();
                sb.AppendLine("### 询问 Schema（参考）");
                sb.AppendLine("```json");
                sb.AppendLine(q.InquirySchema);
                sb.AppendLine("```");
                sb.AppendLine();
                sb.AppendLine("### 解答 Schema（按此填写解答）");
                sb.AppendLine("```json");
                sb.AppendLine(q.AnswerSchema);
                sb.AppendLine("```");
                sb.AppendLine();
                sb.AppendLine("## 解答要求");
                sb.AppendLine("- 仔细阅读询问内容，理解被委托者遇到的歧义");
                sb.AppendLine("- 可使用只读工具（OpenFileWindow/ListDirectory/SearchFiles/SearchContent/GetWorkspaceInfo）调查代码与文档");
                sb.AppendLine("- 针对每个问题给出明确答案，可采纳或修正被委托者的推荐答案");
                sb.AppendLine("- 形成解答后调用 ReplyInquiry 工具提交解答 JSON（须符合解答 Schema）");
                sb.AppendLine("- 解答应直接回答询问的歧义点，提供明确指引");
                sb.AppendLine();
                sb.AppendLine("## 代码阅读引导（精简版）");
                sb.AppendLine("- 阅读代码优先通过文件窗口（OpenFileWindow），搜索只用于发现位置");
                sb.AppendLine("- 窗口内容是观察，行号是元信息，不属于文件真实内容");
                sb.AppendLine("- 需要完整上下文时扩大窗口，不基于片段猜测");
                sb.AppendLine("- 部分文件视图可能遗漏关键依赖、导入或功能，初始视图不足时应主动扩展阅读范围");
            }
        }

        var fragment = new Fragment(buildId + "#f0", sb.ToString());
        var message = new Message(buildId + "#inquiry", AuthorRole.User, new[] { fragment });
        message.Tags.Add("inquiry-content");
        message.Owner = this;
        var entry = new SingleMessageEntry(buildId + "#inquiry-entry", message);
        operations.Add(new InjectOperation("inquiry", entry));
        return operations;
    }

    // ===== 归档序列化（深拷贝用）=====

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        writer.Write("delegationId", DelegationId);
        writer.Write("childArchiveId", ChildArchiveId);
        var arr = new JsonArray();
        foreach (var q in _inquiries)
        {
            arr.Add(new JsonObject
            {
                ["inquiryId"] = q.InquiryId,
                ["inquiryJson"] = q.InquiryJson,
                ["inquirySchema"] = q.InquirySchema,
                ["answerSchema"] = q.AnswerSchema,
            });
        }
        writer.Write("inquiries", arr);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        DelegationId = reader.ReadString("delegationId");
        ChildArchiveId = reader.ReadNullableString("childArchiveId");
        _inquiries.Clear();
        if (reader.ReadArray("inquiries") is { } arr)
        {
            foreach (var item in arr)
            {
                if (item is JsonObject obj)
                {
                    _inquiries.Add(new InquiryEntry(
                        obj.GetNullableString("inquiryId") ?? "",
                        obj.GetNullableString("inquiryJson") ?? "",
                        obj.GetNullableString("inquirySchema") ?? "",
                        obj.GetNullableString("answerSchema") ?? ""));
                }
            }
        }
    }
}
