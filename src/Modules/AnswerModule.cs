using System.Text;
using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 询问-解答记录模块——子 Agent 侧普通模块，询问-解答交互的权威数据容器。
/// 内部以 InquiryAnswerEntry 列表为权威源（每条为"询问 JSON + 解答 JSON"对），
/// AnswerState 状态（Empty/Inquiring/Answered/Closed）为派生门面。
/// 实现 IContextContributor（→ "goal" section，注入询问-解答历史）+
/// IToolVisibilityContributor（Answered→CloseInquiry 可见性，白名单叠加）。
/// 归档序列化：持久化 entries + isClosed + childArchiveId。
/// 注册：SubmitInquiry 工具首次调用时 new + Register + RegisterContributor + RegisterVisibilityContributor。
/// </summary>
[ContextContributor(125)]
public sealed class AnswerModule : ModuleBase, IContextContributor, IToolVisibilityContributor
{
    /// <summary>询问-解答条目——询问 JSON + 解答 JSON 对（解答未到为 null）。</summary>
    public sealed record InquiryAnswerEntry(string InquiryId, string InquiryJson, string? AnswerJson, string SchemaType);

    private readonly List<InquiryAnswerEntry> _entries = new();
    private bool _isClosed;

    /// <summary>子 Agent 归档 ID（SubmitInquiry 归档后写入，崩溃恢复定位用）。</summary>
    public string? ChildArchiveId { get; private set; }

    /// <summary>派生状态门面。</summary>
    public AnswerState State
    {
        get
        {
            if (_isClosed) return AnswerState.Closed;
            if (_entries.Count == 0) return AnswerState.Empty;
            return _entries[^1].AnswerJson is null ? AnswerState.Inquiring : AnswerState.Answered;
        }
    }

    /// <summary>公开无参构造（ArchiveSystem 反射 + 运行时按需 new）。</summary>
    public AnswerModule() { }

    /// <summary>追加询问（AnswerJson=null）。解除 Closed（重入）。返回新条目。</summary>
    public InquiryAnswerEntry AppendInquiry(string inquiryId, string inquiryJson, string schemaType = "inquiry-answer")
    {
        ArgumentNullException.ThrowIfNull(inquiryId);
        ArgumentNullException.ThrowIfNull(inquiryJson);
        _isClosed = false; // 重入：Closed → Inquiring
        var entry = new InquiryAnswerEntry(inquiryId, inquiryJson, null, schemaType);
        _entries.Add(entry);
        return entry;
    }

    /// <summary>填充解答。不存在抛异常；已有解答抛异常。</summary>
    public void FillAnswer(string inquiryId, string answerJson)
    {
        ArgumentNullException.ThrowIfNull(inquiryId);
        ArgumentNullException.ThrowIfNull(answerJson);
        var idx = _entries.FindIndex(e => e.InquiryId == inquiryId);
        if (idx < 0)
            throw new InvalidOperationException($"询问 {inquiryId} 不存在");
        if (_entries[idx].AnswerJson is not null)
            throw new InvalidOperationException($"询问 {inquiryId} 已有解答");
        _entries[idx] = _entries[idx] with { AnswerJson = answerJson };
    }

    /// <summary>关闭当前询问轮次（Closed）。可重入——再 SubmitInquiry 解除 Closed。</summary>
    public void Close()
    {
        _isClosed = true;
    }

    /// <summary>获取当前待解答询问 ID（最后一条 AnswerJson 为 null 的 InquiryId；无则 null）。</summary>
    public string? GetCurrentInquiryId()
    {
        if (_entries.Count == 0) return null;
        return _entries[^1].AnswerJson is null ? _entries[^1].InquiryId : null;
    }

    /// <summary>获取当前待解答询问条目（最后一条 AnswerJson 为 null；无则 null）。</summary>
    public InquiryAnswerEntry? GetCurrentInquiry()
    {
        if (_entries.Count == 0) return null;
        return _entries[^1].AnswerJson is null ? _entries[^1] : null;
    }

    /// <summary>获取所有条目（快照）。</summary>
    public IReadOnlyList<InquiryAnswerEntry> GetEntries() => _entries.AsReadOnly();

    /// <summary>写入子 Agent 归档 ID（SubmitInquiry 归档后调用）。</summary>
    internal void SetChildArchiveId(string? archiveId) => ChildArchiveId = archiveId;

    /// <summary>
    /// 构建上下文：向 "goal" section 注入询问-解答历史记录。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        if (_entries.Count == 0)
            return operations;

        var buildId = Guid.NewGuid().ToString();
        var sb = new StringBuilder();
        sb.AppendLine("## 询问-解答记录");
        for (int i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            sb.AppendLine($"### 第 {i + 1} 轮询问");
            sb.AppendLine("询问:");
            sb.AppendLine(e.InquiryJson);
            if (e.AnswerJson is not null)
            {
                sb.AppendLine("解答:");
                sb.AppendLine(e.AnswerJson);
            }
            else
            {
                sb.AppendLine("解答:（等待中）");
            }
        }

        var fragment = new Fragment(buildId + "#f0", sb.ToString());
        var message = new Message(buildId + "#answer", AuthorRole.User, new[] { fragment });
        message.Tags.Add("answer-record");
        message.Owner = this;
        var entry = new SingleMessageEntry(buildId + "#answer-entry", message);
        operations.Add(new InjectOperation("goal", entry));
        return operations;
    }

    // ===== 工具可见性贡献 =====

    /// <summary>Answered 状态贡献 CloseInquiry 可见性（白名单叠加模型下空集=弃权）。</summary>
    public IReadOnlyCollection<string> GetVisibleTools()
    {
        return State == AnswerState.Answered
            ? new[] { "CloseInquiry" }
            : Array.Empty<string>();
    }

    // ===== 归档序列化 =====

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        writer.Write("isClosed", _isClosed);
        writer.Write("childArchiveId", ChildArchiveId);
        var arr = new JsonArray();
        foreach (var e in _entries)
        {
            arr.Add(new JsonObject
            {
                ["inquiryId"] = e.InquiryId,
                ["inquiryJson"] = e.InquiryJson,
                ["answerJson"] = e.AnswerJson,
                ["schemaType"] = e.SchemaType,
            });
        }
        writer.Write("entries", arr);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        _isClosed = reader.ReadBool("isClosed");
        ChildArchiveId = reader.ReadNullableString("childArchiveId");
        _entries.Clear();
        if (reader.ReadArray("entries") is { } arr)
        {
            foreach (var item in arr)
            {
                if (item is JsonObject obj)
                {
                    _entries.Add(new InquiryAnswerEntry(
                        obj.GetNullableString("inquiryId") ?? "",
                        obj.GetNullableString("inquiryJson") ?? "",
                        obj.GetNullableString("answerJson"),
                        obj.GetNullableString("schemaType") ?? "inquiry-answer"));
                }
            }
        }
    }
}

/// <summary>询问-解答状态机（AnswerModule 派生门面）。</summary>
public enum AnswerState
{
    /// <summary>空——无询问记录。</summary>
    Empty,

    /// <summary>询问中——最后一条询问待解答。</summary>
    Inquiring,

    /// <summary>已解答——最后一条询问已解答，可 CloseInquiry 或继续追问。</summary>
    Answered,

    /// <summary>已关闭——当前轮次结束，可重入（再 SubmitInquiry）。</summary>
    Closed,
}
