namespace Orange.Ams.Context;

using Orange.Ams.Context.Records;

/// <summary>
/// 解析结果类——消息容器条目，封装一次 LLM 回复的 1+2N 消息。
/// 配对字典模型：1 条 AssistantRecord + N 个 (ToolCallRecord, ToolResultRecord?) 配对。
/// </summary>
public sealed class ParseResultEntry : ContainerEntry
{
    private AssistantRecord? _assistantRecord;
    private readonly Dictionary<string, (ToolCallRecord Call, ToolResultRecord? Result)> _toolRecords = new();
    private readonly Lock _lock = new();

    /// <summary>助手消息记录（可能为 null，若 LLM 回复无文本内容）。</summary>
    public AssistantRecord? AssistantRecord
    {
        get { lock (_lock) return _assistantRecord; }
    }

    public ParseResultEntry(string buildId)
        : base(buildId) { }

    /// <summary>设置助手消息记录。</summary>
    public void SetAssistantRecord(AssistantRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_lock)
        {
            _assistantRecord = record;
        }
    }

    /// <summary>注册工具调用记录（key = ToolCallId，Result 初始 null）。</summary>
    public void RegisterToolCall(ToolCallRecord call)
    {
        ArgumentNullException.ThrowIfNull(call);
        lock (_lock)
        {
            _toolRecords[call.ToolCallId] = (call, null);
        }
    }

    /// <summary>设置/更新工具结果记录（与 ToolCallId 配对，幂等——支持 pending→final 更新，ADR 0024）。</summary>
    public void SetToolResult(string toolCallId, ToolResultRecord result)
    {
        ArgumentNullException.ThrowIfNull(toolCallId);
        ArgumentNullException.ThrowIfNull(result);
        lock (_lock)
        {
            if (!_toolRecords.TryGetValue(toolCallId, out var pair))
                throw new InvalidOperationException($"ToolCallId '{toolCallId}' 未注册");
            _toolRecords[toolCallId] = (pair.Call, result);
        }
    }

    /// <summary>获取所有工具调用配对（线程安全快照）。</summary>
    public IReadOnlyList<(ToolCallRecord Call, ToolResultRecord? Result)> GetToolRecords()
    {
        lock (_lock)
        {
            return _toolRecords.Values.ToList().AsReadOnly();
        }
    }

    /// <summary>转换为 sealed Message 列表（1+2N 配对顺序）。</summary>
    public override IReadOnlyList<Message> ToMessages()
    {
        lock (_lock)
        {
            var messages = new List<Message>();

            // 1 条助手消息
            if (_assistantRecord != null)
                messages.Add(_assistantRecord.ToMessage());

            // 2N 条 tool 消息（先所有 call，再所有 result——避免交错导致 FoldMessages 丢弃 call 2+）
            foreach (var (call, _) in _toolRecords.Values)
            {
                messages.Add(call.ToMessage());
            }
            foreach (var (_, result) in _toolRecords.Values)
            {
                if (result != null)
                    messages.Add(result.ToMessage());
            }

            return messages.AsReadOnly();
        }
    }

    /// <summary>
    /// 应用 record 级编辑。原地修改内部 record，保持 ParseResultEntry 结构不变，
    /// 避免展开为 SingleMessageEntry 导致 BuildId 失效。
    /// 仅当所有 record 都被删除时返回空列表。
    /// </summary>
    public override IReadOnlyList<ContainerEntry> ApplyRecordEdits(IReadOnlyList<RecordEdit> edits)
    {
        lock (_lock)
        {
            foreach (var edit in edits)
            {
                if (edit.RecordId is null) continue;

                switch (edit.Action)
                {
                    case EditAction.Replace:
                        ReplaceRecordContent(edit.RecordId, edit.NewContent ?? "");
                        break;
                    case EditAction.Remove:
                        RemoveRecord(edit.RecordId);
                        break;
                }
            }

            // 所有 record 都被删除 → 返回空列表
            if (_assistantRecord is null && _toolRecords.Count == 0)
                return Array.Empty<ContainerEntry>();

            // 返回自身（原地修改后的 ParseResultEntry）
            return new[] { (ContainerEntry)this };
        }
    }

    /// <summary>原地替换指定 recordId 的内容。</summary>
    private void ReplaceRecordContent(string recordId, string newContent)
    {
        if (_assistantRecord?.Id == recordId)
        {
            _assistantRecord = _assistantRecord.WithContent(newContent);
            return;
        }

        var keys = _toolRecords.Keys.ToList();
        foreach (var key in keys)
        {
            var (call, result) = _toolRecords[key];
            if (call.Id == recordId)
            {
                _toolRecords[key] = (call.WithContent(newContent), result);
                return;
            }
            if (result?.Id == recordId)
            {
                _toolRecords[key] = (call, result.WithContent(newContent));
                return;
            }
        }

        // M4 修复：recordId 未匹配时记录日志，避免静默无操作导致上下文不一致
        System.Diagnostics.Debug.WriteLine(
            $"[ParseResultEntry] ReplaceRecordContent 未匹配 recordId: {recordId}");
    }

    /// <summary>原地删除指定 recordId 的 record。</summary>
    private void RemoveRecord(string recordId)
    {
        if (_assistantRecord?.Id == recordId)
        {
            _assistantRecord = null;
            return;
        }

        var keys = _toolRecords.Keys.ToList();
        foreach (var key in keys)
        {
            var (call, result) = _toolRecords[key];
            if (call.Id == recordId)
            {
                _toolRecords.Remove(key);
                return;
            }
            if (result?.Id == recordId)
            {
                _toolRecords[key] = (call, null);
                return;
            }
        }

        // M5 修复：recordId 未匹配时记录日志
        System.Diagnostics.Debug.WriteLine(
            $"[ParseResultEntry] RemoveRecord 未匹配 recordId: {recordId}");
    }
}
