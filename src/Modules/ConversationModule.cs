using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 对话历史模块--核心模块，持有 ContainerEntry 扁平列表。
/// 实现 IContextContributor，构建方法遍历条目列表注入到操作容器。
/// 实现 IToolVisibilityContributor：简化模型下不贡献工具（async_exec 已封存）。
/// 归档序列化：持久化所有 ContainerEntry（UserInputEntry + ParseResultEntry），含 1+2N 配对记录。
/// </summary>
[ContextContributor(100)]
public sealed class ConversationModule : CoreModuleBase, IContextContributor, IToolVisibilityContributor
{
    private readonly List<ContainerEntry> _entries = new();
    private readonly Lock _lock = new();

    /// <summary>回复解析机制（强类型属性）。</summary>
    public ReplyParseSystem? ParseSystem { get; private set; }

    /// <summary>对话历史条目列表（线程安全快照）。</summary>
    public IReadOnlyList<ContainerEntry> Entries
    {
        get { lock (_lock) return _entries.ToList(); }
    }

    /// <summary>追加条目。</summary>
    public void AddEntry(ContainerEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_lock) _entries.Add(entry);
    }

    /// <summary>清空所有对话历史条目（grill 对齐->实现阶段切换时清除对齐过程对话）。</summary>
    public void ClearEntries()
    {
        lock (_lock) _entries.Clear();
        // 通知桥接层刷新 UI 对话历史显示（否则 UI 保留已渲染的旧条目）。
        Owner?.AgentFlow?.PostFlowEvent(ConversationClearedEvent.Instance);
    }

    /// <summary>
    /// 导入对话历史条目（R4 临时 Agent 拷贝父对话历史）。
    /// 浅拷贝 entry 引用到本模块独立列表（不共享父列表实例，entry 对象共享）。
    /// 供 HandleInquirySignalAsync 创建临时 Agent 时拷贝父 ConversationModule entries。
    /// </summary>
    public void ImportConversationEntries(IReadOnlyList<ContainerEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        lock (_lock)
        {
            foreach (var entry in entries)
                _entries.Add(entry);
        }
    }

    /// <summary>添加用户输入（构造 UserRecord -> UserInputEntry -> AddEntry）。</summary>
    public void AddUserInput(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var record = new UserRecord(Guid.NewGuid().ToString(), content, DateTime.UtcNow);
        var entry = new UserInputEntry(Guid.NewGuid().ToString(), record);
        AddEntry(entry);
    }

    /// <summary>
    /// 删除最后一条 UserInputEntry（中断撤回）。
    /// 从列表末尾反向扫描，找到第一个 UserInputEntry 并删除。
    /// 返回 true 表示找到并删除成功，false 表示未找到。
    /// </summary>
    public bool RemoveLastUserInput()
    {
        lock (_lock)
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (_entries[i] is UserInputEntry)
                {
                    _entries.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// 按 BuildId 删除任意 ContainerEntry（供 UI 删除条目用）。
    /// 从头扫描，移除第一条匹配条目。
    /// 返回 true 表示找到并删除成功，false 表示未找到。
    /// </summary>
    public bool RemoveEntry(string buildId)
    {
        ArgumentNullException.ThrowIfNull(buildId);
        lock (_lock)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].BuildId == buildId)
                {
                    _entries.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// 按 recordId 删除对话记录（直接删除，非投影）。
    /// 遍历条目查找包含该 recordId 的 entry，调用 ApplyRecordEdits 执行 Remove。
    /// entry 变空时从列表移除。返回 true 表示找到并删除成功，false 表示未找到。
    /// </summary>
    public bool RemoveRecord(string recordId)
    {
        ArgumentNullException.ThrowIfNull(recordId);
        lock (_lock)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                if (!EntryContainsRecord(entry, recordId)) continue;

                var result = entry.ApplyRecordEdits(new[] { new RecordEdit(recordId, EditAction.Remove, null) });
                if (result.Count == 0)
                    _entries.RemoveAt(i);
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// 按 OwnerRoleId 删除对话条目。遍历条目列表，移除所有主记录 OwnerRoleId 匹配的条目。
    /// ParseResultEntry 检查 AssistantRecord.OwnerRoleId；UserInputEntry 检查 Record.OwnerRoleId。
    /// </summary>
    /// <param name="ownerRoleId">目标 OwnerRoleId。</param>
    /// <returns>删除的条目数。</returns>
    public int RemoveEntriesByOwnerRoleId(string ownerRoleId)
    {
        ArgumentNullException.ThrowIfNull(ownerRoleId);
        var removed = 0;
        lock (_lock)
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                var entry = _entries[i];
                bool match = entry switch
                {
                    ParseResultEntry parseEntry => parseEntry.AssistantRecord?.OwnerRoleId == ownerRoleId,
                    UserInputEntry userInput => userInput.Record.OwnerRoleId == ownerRoleId,
                    _ => false,
                };
                if (match)
                {
                    _entries.RemoveAt(i);
                    removed++;
                }
            }
        }
        return removed;
    }

    /// <summary>检查 entry 是否包含指定 recordId 的记录。</summary>
    private static bool EntryContainsRecord(ContainerEntry entry, string recordId)
    {
        if (entry is UserInputEntry u)
            return u.Record.Id == recordId;
        if (entry is ParseResultEntry p)
        {
            if (p.AssistantRecord?.Id == recordId) return true;
            foreach (var (call, result) in p.GetToolRecords())
            {
                if (call.Id == recordId) return true;
                if (result?.Id == recordId) return true;
            }
        }
        return false;
    }

    /// <summary>构建方法：遍历条目列表注入到操作容器的 conversation section。连续 UserInputEntry 合并为一条 user 消息。</summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        lock (_lock)
        {
            // S12/FQ7：连续 UserInputEntry 合并为一条 user 消息（多 Fragment，内容用 \n\n 分隔）
            // 延迟创建：先累积 Fragment，flush 时才创建合并条目（避免提前快照丢失后续追加内容）
            string? pendingBuildId = null;
            List<Fragment>? pendingFragments = null;

            foreach (var entry in _entries)
            {
                if (entry is UserInputEntry userInput)
                {
                    if (pendingBuildId is not null && pendingFragments is not null)
                    {
                        // 连续 UserInputEntry：追加 Fragment 到待合并列表
                        pendingFragments.Add(new Fragment(
                            Guid.NewGuid().ToString("N") + "#f",
                            userInput.Record.Content));
                        continue;
                    }

                    // 首条 UserInputEntry：开始合并组（延迟创建，flush 时才产出合并条目）
                    pendingBuildId = Guid.NewGuid().ToString();
                    pendingFragments = new List<Fragment>
                    {
                        new(pendingBuildId + "#f0", userInput.Record.Content),
                    };
                    continue;
                }

                // 非 UserInputEntry：先 flush 待合并的 user 消息
                if (pendingBuildId is not null && pendingFragments is not null)
                {
                    operations.Add(new InjectOperation("conversation",
                        CreateMergedUserEntry(pendingBuildId, pendingFragments)));
                    pendingBuildId = null;
                    pendingFragments = null;
                }

                operations.Add(new InjectOperation("conversation", entry));
            }

            // flush 末尾待合并的 user 消息
            if (pendingBuildId is not null && pendingFragments is not null)
                operations.Add(new InjectOperation("conversation",
                    CreateMergedUserEntry(pendingBuildId, pendingFragments)));
        }
        return operations;
    }

    /// <summary>S12：创建合并后的 user 消息条目（多 Fragment）。</summary>
    private static SingleMessageEntry CreateMergedUserEntry(string buildId, List<Fragment> fragments)
    {
        var message = new Message(
            buildId + "#merged",
            AuthorRole.User,
            fragments.ToArray());
        message.Tags.Add(ToolTags.User);
        return new SingleMessageEntry(buildId, message);
    }

    /// <summary>创建附着的 System：ReplyParseSystem。</summary>
    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        ParseSystem = new ReplyParseSystem(this, owner);
        yield return ParseSystem;
    }

    // ===== 工具可见性贡献 =====

    /// <summary>
    /// 贡献工具可见性。简化模型下不贡献任何工具（async_exec 已封存）。
    /// </summary>
    public IReadOnlyCollection<string> GetVisibleTools()
    {
        return Array.Empty<string>();
    }

#if false
    // 封存：async_exec 可见性贡献（简化模型已移除）
    public IReadOnlyCollection<string> GetVisibleTools_WithAsyncExec()
    {
        lock (_lock)
        {
            foreach (var entry in _entries)
            {
                if (entry is ParseResultEntry parseEntry)
                {
                    var records = parseEntry.GetToolRecords();
                    if (records.Count > 0)
                        return new[] { "async_exec" };
                }
            }
        }
        return Array.Empty<string>();
    }
#endif

    // ===== 归档序列化 =====

    /// <summary>无参构造（反射创建空壳 + 外部直接构造）。</summary>
    public ConversationModule() { }

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        var entriesArray = new JsonArray();
        List<ContainerEntry> snapshot;
        lock (_lock) snapshot = _entries.ToList();
        foreach (var entry in snapshot)
        {
            entriesArray.Add(SerializeEntry(entry));
        }
        writer.Write("entries", entriesArray);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        lock (_lock)
        {
            _entries.Clear();
            if (reader.ReadArray("entries") is { } arr)
            {
                foreach (var item in arr)
                {
                    if (item is JsonObject entryObj)
                    {
                        var entry = DeserializeEntry(entryObj);
                        if (entry is not null)
                            _entries.Add(entry);
                    }
                }
            }
        }
    }

    private static JsonObject SerializeEntry(ContainerEntry entry)
    {
        return entry switch
        {
            UserInputEntry u => new JsonObject
            {
                ["type"] = "UserInput",
                ["buildId"] = u.BuildId,
                ["recordId"] = u.Record.Id,
                ["content"] = u.Record.Content,
                ["ownerRoleId"] = u.Record.OwnerRoleId,
                ["createdAt"] = u.Record.CreatedAt.ToString("O"),
            },
            ParseResultEntry p => SerializeParseResultEntry(p),
            _ => new JsonObject { ["type"] = "Unknown" },
        };
    }

    private static JsonObject SerializeParseResultEntry(ParseResultEntry p)
    {
        var obj = new JsonObject
        {
            ["type"] = "ParseResult",
            ["buildId"] = p.BuildId,
        };
        if (p.AssistantRecord is { } ar)
        {
            obj["assistant"] = new JsonObject
            {
                ["id"] = ar.Id,
                ["content"] = ar.Content,
                ["thinkingContent"] = ar.ThinkingContent,
                ["ownerRoleId"] = ar.OwnerRoleId,
                ["createdAt"] = ar.CreatedAt.ToString("O"),
            };
        }
        var toolCalls = new JsonArray();
        foreach (var (call, result) in p.GetToolRecords())
        {
            var pair = new JsonObject
            {
                ["call"] = new JsonObject
                {
                    ["id"] = call.Id,
                    ["toolCallId"] = call.ToolCallId,
                    ["functionName"] = call.FunctionName,
                    ["argumentsJson"] = call.ArgumentsJson,
                    ["ownerRoleId"] = call.OwnerRoleId,
                    ["createdAt"] = call.CreatedAt.ToString("O"),
                },
            };
            if (result is { } rr)
            {
                pair["result"] = new JsonObject
                {
                    ["id"] = rr.Id,
                    ["toolCallId"] = rr.ToolCallId,
                    ["resultJson"] = rr.ResultJson,
                    ["status"] = rr.Status.ToString(),
                    ["ownerRoleId"] = rr.OwnerRoleId,
                    ["createdAt"] = rr.CreatedAt.ToString("O"),
                };
            }
            toolCalls.Add(pair);
        }
        obj["toolCalls"] = toolCalls;
        return obj;
    }

    private static ContainerEntry? DeserializeEntry(JsonObject obj)
    {
        var type = obj.GetNullableString("type");
        return type switch
        {
            "UserInput" => DeserializeUserInputEntry(obj),
            "ParseResult" => DeserializeParseResultEntry(obj),
            _ => null,
        };
    }

    private static UserInputEntry DeserializeUserInputEntry(JsonObject obj)
    {
        var buildId = obj.GetString("buildId", Guid.NewGuid().ToString());
        var recordId = obj.GetString("recordId", Guid.NewGuid().ToString());
        var content = obj.GetString("content");
        var createdAt = DeserializeDateTime(obj, "createdAt");
        var ownerRoleId = obj.GetNullableString("ownerRoleId") ?? "UserInput";
        var record = new UserRecord(recordId, content, createdAt, ownerRoleId);
        return new UserInputEntry(buildId, record);
    }

    private static ParseResultEntry DeserializeParseResultEntry(JsonObject obj)
    {
        var buildId = obj.GetString("buildId", Guid.NewGuid().ToString());
        var entry = new ParseResultEntry(buildId);

        if (obj.GetObject("assistant") is { } aObj)
        {
            var id = aObj.GetString("id", Guid.NewGuid().ToString());
            var content = aObj.GetString("content");
            var thinking = aObj.GetNullableString("thinkingContent");
            var createdAt = DeserializeDateTime(aObj, "createdAt");
            var ownerRoleId = aObj.GetNullableString("ownerRoleId") ?? "";
            entry.SetAssistantRecord(new AssistantRecord(id, content, createdAt, thinking, ownerRoleId));
        }

        if (obj.GetArray("toolCalls") is { } tcArr)
        {
            foreach (var item in tcArr)
            {
                if (item is JsonObject pair && pair.GetObject("call") is { } callObj)
                {
                    var callId = callObj.GetString("id", Guid.NewGuid().ToString());
                    var toolCallId = callObj.GetString("toolCallId");
                    var functionName = callObj.GetString("functionName");
                    var argumentsJson = callObj.GetString("argumentsJson", "{}");
                    var callCreatedAt = DeserializeDateTime(callObj, "createdAt");
                    var callOwnerRoleId = callObj.GetNullableString("ownerRoleId") ?? "";
                    entry.RegisterToolCall(new ToolCallRecord(callId, toolCallId, functionName, argumentsJson, callCreatedAt, callOwnerRoleId));

                    if (pair.GetObject("result") is { } rObj)
                    {
                        var resultId = rObj.GetString("id", Guid.NewGuid().ToString());
                        var resultToolCallId = rObj.GetString("toolCallId");
                        var resultJson = rObj.GetString("resultJson", "{}");
                        var statusStr = rObj.GetString("status", "Success");
                        var status = Enum.TryParse<ToolResultStatus>(statusStr, out var st) ? st : ToolResultStatus.Success;
                        var resultCreatedAt = DeserializeDateTime(rObj, "createdAt");
                        var resultOwnerRoleId = rObj.GetNullableString("ownerRoleId") ?? "";
                        entry.SetToolResult(toolCallId, new ToolResultRecord(resultId, resultToolCallId, resultJson, status, resultCreatedAt, resultOwnerRoleId));
                    }
                }
            }
        }

        return entry;
    }

    /// <summary>从 JSON 对象反序列化 DateTime（ISO 8601 格式），不存在时回退 DateTime.MinValue。</summary>
    private static DateTime DeserializeDateTime(JsonObject obj, string key)
    {
        var s = obj.GetNullableString(key);
        if (!string.IsNullOrEmpty(s) && DateTime.TryParse(s, out var v))
            return v;
        return DateTime.MinValue;
    }
}
