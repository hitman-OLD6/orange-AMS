namespace Orange.Ams.Modules;

using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// 压缩模块--压缩数据容器 + 压缩投影执行 + 权限校验门面（优先度 300）。
/// 按需注册（首次上下文维护时由 RequestContextMaintenance 创建），非维护期间空数据存在，Build 无投影操作时弃权。
/// 双行为 Build：ContextManagerRole 追加投影条目供对照；原 Role 应用投影（替换/删除）。
/// </summary>
[ContextContributor(300)]
public sealed class CompressionModule : ModuleBase, IContextContributor
{
    private readonly List<CompressionProjectionRecord> _projections = new();
    private readonly Lock _lock = new();

    /// <summary>
    /// 桥接层上下文构建模式开关（Q9/Q10.1）。
    /// 默认 true；内核不修改。桥接层可设为 false 请求原对话历史模式（ContextManagerRole Build 弃权）。
    /// </summary>
    public bool IsActive { get; set; } = true;

    public IReadOnlyList<CompressionProjectionRecord> Projections
    {
        get { lock (_lock) return _projections.AsReadOnly(); }
    }

    public CompressionProjectionRecord? FindByRecordId(string recordId)
    {
        lock (_lock) return _projections.FirstOrDefault(p => p.TargetRecordId == recordId);
    }

    public CompressionProjectionRecord? FindByProjectionId(string projectionId)
    {
        lock (_lock) return _projections.FirstOrDefault(p => p.ProjectionId == projectionId);
    }

    // ===== 数据维护 =====

    public CompressionProjectionRecord Upsert(string recordId, CompressionProjectionAction action,
        string? content, string? anchorProjectionId, IReadOnlyList<string>? semanticLog = null)
    {
        if (action is CompressionProjectionAction.ReplaceWithSummary or CompressionProjectionAction.ReplaceWithVerbatimCriticalInfo
            && string.IsNullOrWhiteSpace(content))
            throw new ArgumentException($"{action} 的 content 不能为空。");
        if (action == CompressionProjectionAction.CoveredByAnchor)
        {
            if (string.IsNullOrWhiteSpace(anchorProjectionId))
                throw new ArgumentException("covered_by_anchor 必须提供 anchorProjectionId。");
            var anchor = FindByProjectionId(anchorProjectionId);
            if (anchor is null || anchor.Action != CompressionProjectionAction.ReplaceWithSummary)
                throw new InvalidOperationException($"锚点投影 '{anchorProjectionId}' 不存在或不是 ReplaceWithSummary。");
        }

        var now = DateTime.UtcNow;
        lock (_lock)
        {
            var existing = _projections.FirstOrDefault(p => p.TargetRecordId == recordId);
            if (existing?.Action == CompressionProjectionAction.CoveredByAnchor)
                throw new InvalidOperationException("covered_by_anchor 投影不允许单独修改；请删除锚点后重建。");
            if (existing?.Action == CompressionProjectionAction.ReplaceWithSummary
                && action != CompressionProjectionAction.ReplaceWithSummary)
                DeleteCore(existing.ProjectionId);

            var projectionId = existing?.ProjectionId ?? Guid.NewGuid().ToString("N");
            var createdBy = existing?.CreatedByRoleId ?? "ContextManagerRole";
            var createdAt = existing?.CreatedAt ?? now;
            _projections.RemoveAll(p => p.TargetRecordId == recordId);

            var record = new CompressionProjectionRecord(projectionId, recordId, action, content, anchorProjectionId, semanticLog, createdBy, createdAt, now);
            _projections.Add(record);
            return record;
        }
    }

    public bool Delete(string recordIdOrProjectionId)
    {
        lock (_lock)
        {
            var byProjection = _projections.FirstOrDefault(p => p.ProjectionId == recordIdOrProjectionId);
            if (byProjection is not null)
            {
                if (byProjection.Action == CompressionProjectionAction.CoveredByAnchor)
                    throw new InvalidOperationException("covered_by_anchor 投影不允许单独删除；请删除锚点。");
                DeleteCore(byProjection.ProjectionId);
                return true;
            }
            var byRecord = _projections.FirstOrDefault(p => p.TargetRecordId == recordIdOrProjectionId);
            if (byRecord is null) return false;
            if (byRecord.Action == CompressionProjectionAction.CoveredByAnchor)
                throw new InvalidOperationException("covered_by_anchor 投影不允许单独删除；请删除锚点。");
            DeleteCore(byRecord.ProjectionId);
            return true;
        }
    }

    private void DeleteCore(string projectionId)
    {
        var proj = _projections.FirstOrDefault(p => p.ProjectionId == projectionId);
        if (proj is null) return;
        _projections.RemoveAll(p => p.ProjectionId == projectionId);
        if (proj.Action == CompressionProjectionAction.ReplaceWithSummary)
            _projections.RemoveAll(p => p.Action == CompressionProjectionAction.CoveredByAnchor && p.AnchorProjectionId == projectionId);
    }

    // ===== 直接删除（非投影，直接数据突变）=====

    /// <summary>
    /// 直接从 ConversationModule 删除 record，并级联清理其投影。
    /// 若被删除 record 是锚点（ReplaceWithSummary），级联删除 CoveredByAnchor 投影（被覆盖 record 重现）。
    /// </summary>
    public bool DirectDelete(string recordId)
    {
        var convModule = Owner?.Conversation;
        if (convModule is null) return false;
        var removed = convModule.RemoveRecord(recordId);
        if (!removed) return false;

        lock (_lock)
        {
            var proj = _projections.FirstOrDefault(p => p.TargetRecordId == recordId);
            if (proj is not null)
                DeleteCore(proj.ProjectionId);
        }
        return true;
    }

    // ===== 批量覆盖 Tool 记录 + 语义日志 =====

    /// <summary>
    /// 一次性覆盖多个 tool call/result 记录（+ 中间 Assistant 消息），创建锚点 + 语义日志。
    /// toolCallRecordIds 与 semantics 一一对应；ToolResultRecord 自动查找并覆盖。
    /// </summary>
    public CompressionProjectionRecord CoverToolRecords(
        string anchorRecordId, string summary,
        IReadOnlyList<string> toolCallRecordIds, IReadOnlyList<string> semantics,
        IReadOnlyList<string>? otherCoveredRecordIds)
    {
        if (toolCallRecordIds.Count != semantics.Count)
            throw new ArgumentException("toolCallRecordIds 和 semantics 长度不一致。");
        if (string.IsNullOrWhiteSpace(summary))
            throw new ArgumentException("summary 不能为空。");

        var semanticLog = semantics.ToList();

        // 创建锚点投影（ReplaceWithSummary + 语义日志）
        var anchorProj = Upsert(anchorRecordId, CompressionProjectionAction.ReplaceWithSummary, summary, null, semanticLog);

        // 覆盖 tool call + 自动覆盖对应 ToolResultRecord
        var convModule = Owner?.Conversation;
        for (int i = 0; i < toolCallRecordIds.Count; i++)
        {
            var callId = toolCallRecordIds[i];
            Upsert(callId, CompressionProjectionAction.CoveredByAnchor, null, anchorProj.ProjectionId);

            if (convModule is not null)
            {
                var resultId = FindToolResultRecordId(convModule, callId);
                if (resultId is not null)
                    Upsert(resultId, CompressionProjectionAction.CoveredByAnchor, null, anchorProj.ProjectionId);
            }
        }

        // 覆盖其他 record（中间 Assistant 消息）
        if (otherCoveredRecordIds is not null)
        {
            foreach (var rid in otherCoveredRecordIds)
                Upsert(rid, CompressionProjectionAction.CoveredByAnchor, null, anchorProj.ProjectionId);
        }

        return anchorProj;
    }

    /// <summary>在 ConversationModule 中查找 ToolCallRecord 对应的 ToolResultRecord Id。</summary>
    private static string? FindToolResultRecordId(ConversationModule convModule, string toolCallRecordId)
    {
        foreach (var entry in convModule.Entries)
        {
            if (entry is ParseResultEntry parseEntry)
            {
                foreach (var (call, result) in parseEntry.GetToolRecords())
                {
                    if (call.Id == toolCallRecordId)
                        return result?.Id;
                }
            }
        }
        return null;
    }

    // ===== 语义日志编辑 =====

    public void AddSemanticEntry(string projectionId, string semantic, int? position)
    {
        if (string.IsNullOrWhiteSpace(semantic))
            throw new ArgumentException("semantic 不能为空。");

        lock (_lock)
        {
            var idx = _projections.FindIndex(p => p.ProjectionId == projectionId);
            if (idx < 0) throw new InvalidOperationException($"投影 '{projectionId}' 不存在。");
            var proj = _projections[idx];
            if (proj.SemanticLog is null)
                throw new InvalidOperationException($"投影 '{projectionId}' 不是锚点投影，无语义日志。");

            var log = proj.SemanticLog.ToList();
            if (position.HasValue)
            {
                if (position.Value < 0 || position.Value > log.Count)
                    throw new ArgumentOutOfRangeException(nameof(position));
                log.Insert(position.Value, semantic);
            }
            else
            {
                log.Add(semantic);
            }

            _projections[idx] = proj with { SemanticLog = log, UpdatedAt = DateTime.UtcNow };
        }
    }

    public void DeleteSemanticEntry(string projectionId, int index)
    {
        lock (_lock)
        {
            var idx = _projections.FindIndex(p => p.ProjectionId == projectionId);
            if (idx < 0) throw new InvalidOperationException($"投影 '{projectionId}' 不存在。");
            var proj = _projections[idx];
            if (proj.SemanticLog is null)
                throw new InvalidOperationException($"投影 '{projectionId}' 不是锚点投影，无语义日志。");

            var log = proj.SemanticLog.ToList();
            if (index < 0 || index >= log.Count)
                throw new ArgumentOutOfRangeException(nameof(index));
            log.RemoveAt(index);

            _projections[idx] = proj with { SemanticLog = log, UpdatedAt = DateTime.UtcNow };
        }
    }

    public void UpdateSemanticEntry(string projectionId, int index, string newSemantic)
    {
        if (string.IsNullOrWhiteSpace(newSemantic))
            throw new ArgumentException("newSemantic 不能为空。");

        lock (_lock)
        {
            var idx = _projections.FindIndex(p => p.ProjectionId == projectionId);
            if (idx < 0) throw new InvalidOperationException($"投影 '{projectionId}' 不存在。");
            var proj = _projections[idx];
            if (proj.SemanticLog is null)
                throw new InvalidOperationException($"投影 '{projectionId}' 不是锚点投影，无语义日志。");

            var log = proj.SemanticLog.ToList();
            if (index < 0 || index >= log.Count)
                throw new ArgumentOutOfRangeException(nameof(index));
            log[index] = newSemantic;

            _projections[idx] = proj with { SemanticLog = log, UpdatedAt = DateTime.UtcNow };
        }
    }

    // ===== Build 方法（双行为模型）=====

    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        var currentRole = Owner?.Role?.RoleId ?? "";
        List<CompressionProjectionRecord> snapshot;
        lock (_lock) snapshot = _projections.ToList();

        // grill-context-section-ordering（S7）：投影覆盖双对话历史 section（conversation=最新 + conversation-long=长期）
        var injectOps = operations.Operations
            .OfType<InjectOperation>()
            .Where(op => op.Section is "conversation" or "conversation-long")
            .ToList();

        if (currentRole == "ContextManagerRole")
        {
            // 桥接层请求原对话历史模式 -> 弃权
            if (!IsActive) return operations;
            // 追加投影条目供 ContextManagerRole 对照原文与投影效果
            AppendProjectionEntries(operations, injectOps, snapshot);
            return operations;
        }

        // 原 Role：无投影时弃权
        if (snapshot.Count == 0) return operations;
        ApplyProjections(operations, snapshot);
        return operations;
    }

    /// <summary>
    /// ContextManagerRole 分支：对每个存在投影的 record，追加投影后条目（InsertAfterOperation）。
    /// 同一 entry 多个投影时链式 InsertAfter，保持正序。
    /// </summary>
    private static void AppendProjectionEntries(ContextOperationContainer operations,
        List<InjectOperation> injectOps, List<CompressionProjectionRecord> snapshot)
    {
        foreach (var injectOp in injectOps)
        {
            if (injectOp.Entry is ParseResultEntry parseEntry)
            {
                var projectionEntries = new List<ContainerEntry>();
                // AssistantRecord
                if (parseEntry.AssistantRecord is { } ar)
                {
                    var proj = snapshot.FirstOrDefault(p => p.TargetRecordId == ar.Id);
                    if (proj is not null) projectionEntries.Add(BuildProjectionAppendEntry(proj));
                }
                // ToolCallRecord + ToolResultRecord
                foreach (var (call, result) in parseEntry.GetToolRecords())
                {
                    var cp = snapshot.FirstOrDefault(p => p.TargetRecordId == call.Id);
                    if (cp is not null) projectionEntries.Add(BuildProjectionAppendEntry(cp));
                    if (result is { } rr)
                    {
                        var rp = snapshot.FirstOrDefault(p => p.TargetRecordId == rr.Id);
                        if (rp is not null) projectionEntries.Add(BuildProjectionAppendEntry(rp));
                    }
                }

                if (projectionEntries.Count == 0) continue;

                // 链式 InsertAfter：第一个用 parseEntry.BuildId，后续用前一个新条目的 BuildId。
                // S7：投影条目跟随目标条目所在 section（injectOp.Section）。
                var prevBuildId = parseEntry.BuildId;
                foreach (var entry in projectionEntries)
                {
                    operations.Add(new InsertAfterOperation(injectOp.Section, prevBuildId, entry));
                    prevBuildId = entry.BuildId;
                }
            }
            else if (injectOp.Entry is UserInputEntry uie)
            {
                var proj = snapshot.FirstOrDefault(p => p.TargetRecordId == uie.Record.Id);
                if (proj is null) continue;

                var entry = BuildProjectionAppendEntry(proj);
                operations.Add(new InsertAfterOperation(injectOp.Section, uie.BuildId, entry));
            }
        }
    }

    /// <summary>
    /// 构建投影追加条目：含 projectionId + action + 投影内容，供 ContextManagerRole 对照。
    /// </summary>
    private static SingleMessageEntry BuildProjectionAppendEntry(CompressionProjectionRecord proj)
    {
        var contentText = proj.Action is CompressionProjectionAction.ReplaceWithSummary
            or CompressionProjectionAction.ReplaceWithVerbatimCriticalInfo
            ? (string.IsNullOrWhiteSpace(proj.Content) ? "<空>" : proj.Content)
            : "<空>";
        var text = $"[投影 projectionId:{proj.ProjectionId} action:{proj.Action}]\n{contentText}";

        // 锚点投影含语义日志时追加显示（带索引）
        if (proj.SemanticLog is { } log && log.Count > 0)
        {
            text += "\n[语义日志]";
            for (int i = 0; i < log.Count; i++)
                text += $"\n{i}: {log[i]}";
        }

        var buildId = Guid.NewGuid().ToString();
        var fragment = new Fragment(buildId + "#f", text);
        var message = new Message(buildId + "#m", AuthorRole.User, new[] { fragment });
        return new SingleMessageEntry(buildId, message);
    }

    /// <summary>
    /// 原 Role 分支：扫描操作容器中由 RecordPostProcessModule 生成的 SingleMessageEntry，
    /// 对匹配投影的 record 应用条目级替换/删除。
    /// 使用 ReplaceOperation/RemoveOperation（条目级）而非 ReplaceRecordOperation/RemoveRecordOperation（记录级），
    /// 因为 RecordPostProcessModule 已将 ParseResultEntry 展开为 SingleMessageEntry，
    /// 而 SingleMessageEntry 不支持记录级编辑。
    /// </summary>
    private static void ApplyProjections(ContextOperationContainer operations,
        List<CompressionProjectionRecord> snapshot)
    {
        // 快照操作列表，避免遍历时添加新操作导致集合修改异常
        var opsSnapshot = operations.Operations.ToList();

        foreach (var op in opsSnapshot)
        {
            // UserInputEntry 处理（RecordPostProcessModule 不展开 UserInputEntry）。
            // S7：投影作用于双对话历史 section，替换/删除跟随目标条目所在 section。
            if (op is InjectOperation injUie && injUie.Section is "conversation" or "conversation-long" && injUie.Entry is UserInputEntry uie)
            {
                var uieProj = snapshot.FirstOrDefault(p => p.TargetRecordId == uie.Record.Id);
                if (uieProj is not null)
                {
                    switch (uieProj.Action)
                    {
                        case CompressionProjectionAction.ReplaceWithSummary:
                        case CompressionProjectionAction.ReplaceWithVerbatimCriticalInfo:
                            if (!string.IsNullOrWhiteSpace(uieProj.Content))
                            {
                                var uieNewMsg = new Message(
                                    Guid.NewGuid().ToString(),
                                    uie.Record.Author,
                                    new[] { new Fragment(Guid.NewGuid().ToString(), uieProj.Content) });
                                operations.Add(new ReplaceOperation(injUie.Section, uie.BuildId,
                                    new SingleMessageEntry(Guid.NewGuid().ToString(), uieNewMsg)));
                            }
                            break;
                        case CompressionProjectionAction.ReplaceWithEmpty:
                        case CompressionProjectionAction.CoveredByAnchor:
                            operations.Add(new RemoveOperation(injUie.Section, uie.BuildId));
                            break;
                    }
                }
                continue;
            }

            string? entryBuildId = null;
            string? section = null;
            SingleMessageEntry? sme = null;

            if (op is ReplaceOperation rep && rep.Section is "conversation" or "conversation-long" && rep.NewEntry is SingleMessageEntry rsme)
            {
                sme = rsme;
                entryBuildId = rep.TargetBuildId;
                section = rep.Section;
            }
            else if (op is InsertAfterOperation iaf && iaf.Section is "conversation" or "conversation-long" && iaf.Entry is SingleMessageEntry isme)
            {
                sme = isme;
                entryBuildId = isme.BuildId;
                section = iaf.Section;
            }
            else if (op is InjectOperation inj && inj.Section is "conversation" or "conversation-long" && inj.Entry is SingleMessageEntry jsme)
            {
                sme = jsme;
                entryBuildId = jsme.BuildId;
                section = inj.Section;
            }

            if (sme is null || entryBuildId is null || section is null) continue;

            var recordId = sme.Message.Id;
            var proj = snapshot.FirstOrDefault(p => p.TargetRecordId == recordId);
            if (proj is null) continue;

            switch (proj.Action)
            {
                case CompressionProjectionAction.ReplaceWithSummary:
                case CompressionProjectionAction.ReplaceWithVerbatimCriticalInfo:
                    if (!string.IsNullOrWhiteSpace(proj.Content))
                    {
                        var newBuildId = Guid.NewGuid().ToString();
                        var newMsg = new Message(
                            Guid.NewGuid().ToString(),
                            sme.Message.Author,
                            new[] { new Fragment(Guid.NewGuid().ToString(), proj.Content) });
                        operations.Add(new ReplaceOperation(section, entryBuildId,
                            new SingleMessageEntry(newBuildId, newMsg)));

                        // 锚点投影含语义日志时，插入伪装 Tool 记录
                        // 注意：ApplyReplace 保留原始 BuildId 在 buildIdIndex 中（old with { Entry = newEntry }），
                        // 新条目的 BuildId 不会注册到索引，因此 InsertAfterOperation 必须使用 entryBuildId 而非 newBuildId。
                        if (proj.SemanticLog is { } log && log.Count > 0)
                        {
                            var (fakeCall, fakeResult) = BuildDisguisedToolRecords(proj.ProjectionId, log);
                            operations.Add(new InsertAfterOperation(section, entryBuildId, fakeCall));
                            operations.Add(new InsertAfterOperation(section, fakeCall.BuildId, fakeResult));
                        }
                    }
                    break;
                case CompressionProjectionAction.ReplaceWithEmpty:
                case CompressionProjectionAction.CoveredByAnchor:
                    operations.Add(new RemoveOperation(section, entryBuildId));
                    break;
            }
        }
    }

    /// <summary>
    /// 构建伪装 Tool 记录（ToolCall + ToolResult 对），承载 Tool 语义日志。
    /// FunctionName = "__semantic_log__"，ArgumentsJson = 语义日志 JSON string 数组，
    /// ToolResult = {"status":"compressed","count":N}。
    /// </summary>
    private static (SingleMessageEntry callEntry, SingleMessageEntry resultEntry) BuildDisguisedToolRecords(
        string projectionId, IReadOnlyList<string> semanticLog)
    {
        var toolCallId = $"__semantic_log__#{projectionId}";
        var argumentsJson = JsonSerializer.Serialize(semanticLog);

        // 伪装 ToolCall
        var callBuildId = Guid.NewGuid().ToString();
        var callFragment = new Fragment(callBuildId + "#f", argumentsJson);
        var toolCalls = new[] { new MessageToolCall(toolCallId, "__semantic_log__", argumentsJson) };
        var callMsg = new Message(callBuildId + "#m", AuthorRole.Assistant, new[] { callFragment }, toolCalls, null);
        callMsg.Tags.Add(ToolTags.ToolCall);
        var callEntry = new SingleMessageEntry(callBuildId, callMsg);

        // 伪装 ToolResult
        var resultBuildId = Guid.NewGuid().ToString();
        var resultJson = $"{{\"status\":\"compressed\",\"count\":{semanticLog.Count}}}";
        var resultFragment = new Fragment(resultBuildId + "#f", resultJson);
        var resultMsg = new Message(resultBuildId + "#m", AuthorRole.Tool, new[] { resultFragment }, null, toolCallId);
        resultMsg.Tags.Add(ToolTags.ToolResult);
        var resultEntry = new SingleMessageEntry(resultBuildId, resultMsg);

        return (callEntry, resultEntry);
    }

    // ===== 权限校验门面 =====

    /// <summary>
    /// 校验当前处于活跃的上下文维护内部委托中。
    /// 查 InternalDelegationContextModule.BackendModule，校验 TargetRoleId=="ContextManagerRole" + IsActive + Owner.Role.RoleId=="ContextManagerRole"。
    /// 返回 OriginRoleId。失败抛 InvalidOperationException。
    /// </summary>
    public string RequireActiveContextMaintenanceContext()
    {
        var contextModule = Owner?.GetModules<InternalDelegationContextModule>().FirstOrDefault();
        var backendModule = contextModule?.BackendModule
            ?? throw new InvalidOperationException("没有活跃的上下文维护内部委托。上下文维护写入工具只能在 ContextMaintenance 内部委托中使用。");

        if (backendModule.TargetRoleId != "ContextManagerRole")
            throw new InvalidOperationException($"内部委托目标 Role 不是 ContextManagerRole（实际：{backendModule.TargetRoleId}）。");

        if (!IsActive)
            throw new InvalidOperationException("CompressionModule.IsActive 为 false，上下文维护写入不可用。");

        if (Owner?.Role?.RoleId != "ContextManagerRole")
            throw new InvalidOperationException("只能在 ContextManagerRole 下使用上下文维护写入工具。");

        return backendModule.OriginRoleId;
    }

    public void ValidateCompressionTarget(ConversationRecord record, string originRoleId)
    {
        if (record.OwnerRoleId == originRoleId) return;
        if (record.OwnerRoleId == "UserInput") return;
        // 多阶段场景：originRoleId 属于某个 PhaseRoleIds 集合时，允许压缩同集合内所有 phase role 的 record
        var phaseMgmt = Owner?.GetModule<PhaseManagementModule>();
        if (phaseMgmt is not null && phaseMgmt.PhaseRoleIds.Contains(originRoleId)
            && phaseMgmt.PhaseRoleIds.Contains(record.OwnerRoleId))
            return;
        throw new InvalidOperationException($"不能压缩 OwnerRoleId='{record.OwnerRoleId}' 的 record。只能压缩 originRoleId='{originRoleId}'、同阶段循环中的其他 phase role、或 UserInput 的 record。");
    }

    // ===== 归档 =====

    protected override void WriteArchive(ArchiveWriter writer)
    {
        List<CompressionProjectionRecord> snapshot;
        lock (_lock) snapshot = _projections.ToList();
        var array = new JsonArray();
        foreach (var p in snapshot)
        {
            array.Add(new JsonObject
            {
                ["projectionId"] = p.ProjectionId,
                ["targetRecordId"] = p.TargetRecordId,
                ["action"] = p.Action.ToString(),
                ["content"] = p.Content,
                ["anchorProjectionId"] = p.AnchorProjectionId,
                ["semanticLog"] = p.SemanticLog is not null
                    ? new JsonArray(p.SemanticLog.Select(s => (JsonNode)JsonValue.Create(s)).ToArray())
                    : null,
                ["createdByRoleId"] = p.CreatedByRoleId,
                ["createdAt"] = p.CreatedAt.ToString("O"),
                ["updatedAt"] = p.UpdatedAt.ToString("O"),
            });
        }
        writer.Write("projections", array);
        // IsActive 不持久化（桥接层运行时状态，读档默认 true）
    }

    protected override void ReadArchive(ArchiveReader reader)
    {
        lock (_lock)
        {
            _projections.Clear();
            if (reader.ReadArray("projections") is { } arr)
            {
                foreach (var item in arr)
                {
                    if (item is JsonObject obj)
                    {
                        var actionStr = obj.GetNullableString("action") ?? "ReplaceWithSummary";
                        Enum.TryParse<CompressionProjectionAction>(actionStr, out var action);
                        _projections.Add(new CompressionProjectionRecord(
                            obj.GetString("projectionId", Guid.NewGuid().ToString("N")),
                            obj.GetString("targetRecordId", ""),
                            action,
                            obj.GetNullableString("content"),
                            obj.GetNullableString("anchorProjectionId"),
                            ReadSemanticLog(obj),
                            obj.GetString("createdByRoleId", "ContextManagerRole"),
                            ParseDateTime(obj, "createdAt"),
                            ParseDateTime(obj, "updatedAt")));
                    }
                }
            }
        }
        // IsActive 默认 true（不读档）
        IsActive = true;
    }

    private static DateTime ParseDateTime(JsonObject obj, string key)
    {
        var s = obj.GetNullableString(key);
        return !string.IsNullOrEmpty(s) && DateTime.TryParse(s, out var d) ? d : DateTime.UtcNow;
    }

    /// <summary>从归档 JSON 读取语义日志（string 数组），不存在时返回 null。</summary>
    private static IReadOnlyList<string>? ReadSemanticLog(JsonObject obj)
    {
        if (obj.GetArray("semanticLog") is not { } arr) return null;
        var list = new List<string>();
        foreach (var item in arr)
        {
            if (item is JsonValue v && v.TryGetValue<string>(out var s))
                list.Add(s);
            else if (item?.ToString() is { } str)
                list.Add(str);
        }
        return list.Count > 0 ? list : null;
    }
}
