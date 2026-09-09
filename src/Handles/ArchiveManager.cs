using System.Text.Json.Nodes;

using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams.Handles;

/// <summary>
/// 归档管理器（Archive Manager）——内核层组件，由 [agent 任务](CONTEXT.md)（AT）持有/下辖。
/// 负责句柄元数据（<see cref="AgentArchiveMetadata"/>）的引用 + 文件/数据持久化（写静态归档文件 / 读静态归档文件）。
/// AT 维护句柄实例 + 元数据的完整视图（内存态），归档管理器是该视图的持久化端。
/// 分两层（Q8 裁定 a）：
///   - 持久化 I/O 核心（app 级，跨 AT 复用）：读写静态归档文件、index.json/meta.json——无 AT 也可用；
///   - 句柄元数据视图（AT 下辖）：AT 持有的内存句柄元数据视图 + 写入口。
/// 本类持有 <see cref="IArchiveStore"/>（持久化 I/O 核心）+ 句柄元数据内存字典
/// （dict&lt;父句柄Id, List&lt;AgentArchiveMetadata&gt;&gt;，与句柄树字典同构）。
/// </summary>
public sealed class ArchiveManager
{
    /// <summary>句柄元数据内存字典（dict&lt;父句柄Id, List&lt;AgentArchiveMetadata&gt;&gt;，与句柄树字典同构）。</summary>
    private readonly Dictionary<string, List<AgentArchiveMetadata>> _byParent = new();

    /// <summary>反向索引：句柄 Id → 元数据（按句柄 Id 查询/移除用）。</summary>
    private readonly Dictionary<string, AgentArchiveMetadata> _byHandleId = new();

    /// <summary>存档存储后端（持久化 I/O 核心，app 级跨 AT 复用）。</summary>
    public IArchiveStore Store { get; }

    public ArchiveManager(IArchiveStore store)
    {
        Store = store ?? throw new ArgumentNullException(nameof(store));
    }

    // ═══════════════════════════════════════════
    //  句柄元数据视图（AT 下辖，内存态）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 登记句柄元数据——挂到父句柄下（与句柄树字典同构：父句柄 Id → 子句柄元数据列表）。
    /// 重复登记（同 HandleId）幂等覆盖。
    /// </summary>
    public void Register(AgentArchiveMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        // 覆盖旧值（先移除反向索引旧条目）
        if (_byHandleId.TryGetValue(metadata.HandleId, out var old))
        {
            if (old.ParentHandleId is not null
                && _byParent.TryGetValue(old.ParentHandleId, out var oldList))
            {
                oldList.Remove(old);
            }
        }

        if (metadata.ParentHandleId is not null)
        {
            if (!_byParent.TryGetValue(metadata.ParentHandleId, out var list))
            {
                list = new List<AgentArchiveMetadata>();
                _byParent[metadata.ParentHandleId] = list;
            }
            list.Add(metadata);
        }

        _byHandleId[metadata.HandleId] = metadata;
    }

    /// <summary>查询某父句柄下的子句柄元数据（快照）。无子句柄返回空列表。</summary>
    public IReadOnlyList<AgentArchiveMetadata> GetChildren(string parentHandleId)
    {
        ArgumentNullException.ThrowIfNull(parentHandleId);
        return _byParent.TryGetValue(parentHandleId, out var list)
            ? list.ToArray()
            : Array.Empty<AgentArchiveMetadata>();
    }

    /// <summary>按句柄 Id 查询元数据。找不到返回 null。</summary>
    public AgentArchiveMetadata? Find(string handleId)
    {
        ArgumentNullException.ThrowIfNull(handleId);
        return _byHandleId.TryGetValue(handleId, out var meta) ? meta : null;
    }

    /// <summary>移除句柄元数据（句柄销毁时调用）。幂等。</summary>
    public void Remove(string handleId)
    {
        ArgumentNullException.ThrowIfNull(handleId);
        if (!_byHandleId.Remove(handleId, out var meta))
            return;
        if (meta.ParentHandleId is not null
            && _byParent.TryGetValue(meta.ParentHandleId, out var list))
        {
            list.Remove(meta);
            if (list.Count == 0)
                _byParent.Remove(meta.ParentHandleId);
        }
    }

    /// <summary>全部句柄元数据快照（分层写入 agent 存档用）。</summary>
    public IReadOnlyList<AgentArchiveMetadata> AllMetadata() => _byHandleId.Values.ToArray();

    /// <summary>
    /// 读档恢复——从扁平元数据列表重建内存字典（逐层恢复 → 汇总到 AT 内存字典）。
    /// 不覆盖现有条目（读档恢复的是持久化副本，运行中的元数据优先）。
    /// </summary>
    public void Restore(IEnumerable<AgentArchiveMetadata> metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        foreach (var meta in metadata)
        {
            if (_byHandleId.ContainsKey(meta.HandleId))
                continue; // 运行中元数据优先
            Register(meta);
        }
    }

    // ═══════════════════════════════════════════
    //  AT 归档快照（S9/I11：主 agent 归档时聚合写 meta.json）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 构建 AT 归档快照——聚合当前内存字典的全部句柄元数据为句柄树快照列表
    /// （每句柄节点记 HandleId/父HandleId/TargetAgentId/Purpose/DelegationTypeId/ChildArchiveId）。
    /// 由 ArchiveSystem 在主 agent 归档时调用，写入 meta.json 扩展字段。
    /// </summary>
    public List<HandleSnapshotEntry> BuildSnapshot(Agent mainAgent)
    {
        ArgumentNullException.ThrowIfNull(mainAgent);
        var snapshot = new List<HandleSnapshotEntry>(_byHandleId.Count);
        foreach (var meta in _byHandleId.Values)
        {
            var agent = ResolveAgent(meta, mainAgent);
            snapshot.Add(new HandleSnapshotEntry
            {
                HandleId = meta.HandleId,
                ParentHandleId = meta.ParentHandleId,
                TargetAgentId = meta.TargetAgentId,
                Purpose = meta.Purpose,
                DelegationTypeId = meta.DelegationTypeId,
                ChildArchiveId = meta.ChildArchiveId,
                IsMainChannel = meta.IsMainChannel,
                StepId = meta.StepId,
                SuspendedStepId = agent?.AgentFlow?.SuspendedStepId,
                PendingToolMetas = agent?.ToolRegistry?.GetToolArchives().ToList() ?? new List<ToolArchiveMetadata>(),
                PendingAgentMetas = GetChildren(meta.HandleId).ToList(),
            });
        }
        return snapshot;
    }

    /// <summary>解析句柄元数据对应的 agent 实例（主 agent 直接取，子 agent 经注册表；已销毁/未注册返回 null）。</summary>
    private static Agent? ResolveAgent(AgentArchiveMetadata meta, Agent mainAgent)
    {
        if (meta.TargetAgentId is not Guid agentId)
            return null;
        if (agentId == mainAgent.Id)
            return mainAgent;
        return AgentRegistry.Get(agentId);
    }

    /// <summary>
    /// 归档管理器持久化入口（I2-a，白名单成员 PersistSnapshot）——归档调用链第三层：
    /// 直接经主 agent 流程归档入口写「当前步骤 Id + 步骤片段」（[CallerMemberName] = "PersistSnapshot"）。
    /// </summary>
    public void PersistSnapshot(ArchiveWriter writer, Agent mainAgent)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(mainAgent);
        mainAgent.AgentFlow?.ArchiveCurrentStep(writer);
    }

    // ═══════════════════════════════════════════
    //  AT 快照序列化/反序列化（at-snapshot.json，I7/I10-a）
    // ═══════════════════════════════════════════

    /// <summary>序列化 AT 归档快照为 JsonObject（at-snapshot.json = { mainAgentId, archivedAt, nodes: [...] }）。</summary>
    public static JsonObject SerializeSnapshot(Guid mainAgentId, DateTime archivedAt, IReadOnlyList<HandleSnapshotEntry> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var nodesArr = new JsonArray();
        foreach (var node in nodes)
            nodesArr.Add(SerializeSnapshotNode(node));
        return new JsonObject
        {
            ["mainAgentId"] = mainAgentId.ToString(),
            ["archivedAt"] = archivedAt.ToString("O"),
            ["nodes"] = nodesArr,
        };
    }

    /// <summary>反序列化 AT 归档快照（at-snapshot.json 内容）。</summary>
    public static (Guid MainAgentId, DateTime ArchivedAt, List<HandleSnapshotEntry> Nodes) DeserializeSnapshot(JsonObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        var mainAgentId = Guid.TryParse(obj.GetNullableString("mainAgentId"), out var mid) ? mid : Guid.Empty;
        var archivedAt = DateTime.TryParse(obj.GetNullableString("archivedAt"), out var at) ? at : DateTime.UtcNow;
        var nodes = new List<HandleSnapshotEntry>();
        if (obj["nodes"] is JsonArray nodesArr)
        {
            foreach (var item in nodesArr)
            {
                if (item is JsonObject nodeObj)
                    nodes.Add(DeserializeSnapshotNode(nodeObj));
            }
        }
        return (mainAgentId, archivedAt, nodes);
    }

    private static JsonObject SerializeSnapshotNode(HandleSnapshotEntry node)
    {
        var toolMetas = new JsonArray();
        foreach (var m in node.PendingToolMetas)
            toolMetas.Add(SerializeToolMeta(m));
        var agentMetas = new JsonArray();
        foreach (var m in node.PendingAgentMetas)
            agentMetas.Add(Serialize(m));
        var obj = new JsonObject
        {
            ["handleId"] = node.HandleId,
            ["targetAgentId"] = node.TargetAgentId?.ToString(),
            ["stepId"] = node.StepId,
            ["suspendedStepId"] = node.SuspendedStepId,
            ["purpose"] = node.Purpose,
            ["delegationTypeId"] = node.DelegationTypeId,
            ["childArchiveId"] = node.ChildArchiveId,
            ["pendingToolMetas"] = toolMetas,
            ["pendingAgentMetas"] = agentMetas,
        };
        if (node.IsMainChannel)
            obj["isMainChannel"] = true;
        if (node.ParentHandleId is not null)
        if (node.ParentHandleId is not null)
            obj["parentHandleId"] = node.ParentHandleId;
        return obj;
    }

    private static JsonObject SerializeToolMeta(ToolArchiveMetadata m)
        => new()
        {
            ["toolCallId"] = m.ToolCallId,
            ["functionName"] = m.FunctionName,
            ["argumentsJson"] = m.ArgumentsJson,
            ["timeoutTicks"] = m.Timeout.Ticks,
            ["layer"] = m.Layer,
            ["ownerEntryBuildId"] = m.OwnerEntryBuildId,
        };

    private static HandleSnapshotEntry DeserializeSnapshotNode(JsonObject obj)
    {
        var entry = new HandleSnapshotEntry
        {
            HandleId = obj.GetNullableString("handleId") ?? "",
            ParentHandleId = obj.GetNullableString("parentHandleId"),
            TargetAgentId = Guid.TryParse(obj.GetNullableString("targetAgentId"), out var tid) ? tid : null,
            Purpose = obj.GetNullableString("purpose"),
            DelegationTypeId = obj.GetNullableString("delegationTypeId"),
            ChildArchiveId = obj.GetNullableString("childArchiveId"),
            IsMainChannel = obj["isMainChannel"]?.GetValue<bool>() == true,
            StepId = obj.GetNullableString("stepId") ?? "",
            SuspendedStepId = obj.GetNullableString("suspendedStepId"),
        };
        if (obj["pendingToolMetas"] is JsonArray toolArr)
            entry.PendingToolMetas = DeserializeToolMetas(toolArr);
        if (obj["pendingAgentMetas"] is JsonArray agentArr)
            entry.PendingAgentMetas = DeserializeList(agentArr).ToList();
        return entry;
    }

    private static List<ToolArchiveMetadata> DeserializeToolMetas(JsonArray arr)
    {
        var result = new List<ToolArchiveMetadata>();
        foreach (var item in arr)
        {
            if (item is not JsonObject obj)
                continue;
            var toolCallId = obj.GetNullableString("toolCallId");
            var functionName = obj.GetNullableString("functionName");
            if (string.IsNullOrWhiteSpace(toolCallId) || string.IsNullOrWhiteSpace(functionName))
                continue;
            result.Add(new ToolArchiveMetadata
            {
                ToolCallId = toolCallId,
                FunctionName = functionName,
                ArgumentsJson = obj.GetNullableString("argumentsJson") ?? "{}",
                Timeout = TimeSpan.FromTicks(obj["timeoutTicks"]?.GetValue<long>() ?? 0),
                Layer = obj.GetNullableString("layer"),
                OwnerEntryBuildId = obj.GetNullableString("ownerEntryBuildId") ?? "",
            });
        }
        return result;
    }

    // ═══════════════════════════════════════════
    //  序列化/反序列化（句柄元数据 ↔ 中性数据载体，供 ArchiveSystem 写入/读取 agent 存档）
    // ═══════════════════════════════════════════

    /// <summary>序列化单个句柄元数据为 JsonObject（ReadyToRetry/ArchiveState 已移除——恢复由 StepId 推导）。</summary>
    public static JsonObject Serialize(AgentArchiveMetadata meta)
    {
        ArgumentNullException.ThrowIfNull(meta);
        var reportsArr = new JsonArray();
        foreach (var r in meta.Reports)
            reportsArr.Add(SerializeReport(r));
        var obj = new JsonObject
        {
            ["handleId"] = meta.HandleId,
            ["targetAgentId"] = meta.TargetAgentId?.ToString(),
            ["stepId"] = meta.StepId,
            ["intent"] = meta.Intent.ToString(),
            ["pendingUserInput"] = meta.PendingUserInput,
            ["conversationBoundary"] = meta.ConversationBoundary,
            ["archivedAt"] = meta.ArchivedAt.ToString("O"),
            ["purpose"] = meta.Purpose,
            ["delegationTypeId"] = meta.DelegationTypeId,
            ["childArchiveId"] = meta.ChildArchiveId,
            ["reports"] = reportsArr,
        };
        if (meta.IsMainChannel)
            obj["isMainChannel"] = true;
        if (meta.ParentHandleId is not null)
            obj["parentHandleId"] = meta.ParentHandleId;
        return obj;
    }

    /// <summary>序列化单个汇报条目为 JsonObject。</summary>
    private static JsonObject SerializeReport(ReportEntry report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new JsonObject
        {
            ["reportTypeId"] = report.ReportTypeId,
            ["reportJson"] = report.ReportJson,
            ["ownerRoleId"] = report.OwnerRoleId,
            ["submittedAt"] = report.SubmittedAt.ToString("O"),
        };
    }

    /// <summary>反序列化单个句柄元数据（缺失字段容错，读档恢复用）。</summary>
    public static AgentArchiveMetadata Deserialize(JsonObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        var handleId = obj.GetNullableString("handleId") ?? "";
        Guid? targetAgentId = Guid.TryParse(obj.GetNullableString("targetAgentId"), out var tid) ? tid : null;
        var intent = Enum.TryParse<ArchiveIntent>(obj.GetNullableString("intent"), out var it) ? it : ArchiveIntent.StopTerminate;

        var reports = new List<ReportEntry>();
        if (obj["reports"] is JsonArray reportsArr)
        {
            foreach (var item in reportsArr)
            {
                if (item is JsonObject reportObj)
                {
                    var typeId = reportObj.GetNullableString("reportTypeId");
                    var reportJson = reportObj.GetNullableString("reportJson");
                    if (!string.IsNullOrEmpty(typeId) && reportJson is not null)
                    {
                        reports.Add(new ReportEntry
                        {
                            ReportTypeId = typeId,
                            ReportJson = reportJson,
                            OwnerRoleId = reportObj.GetNullableString("ownerRoleId"),
                            SubmittedAt = DateTime.TryParse(reportObj.GetNullableString("submittedAt"), out var sat) ? sat : DateTime.UtcNow,
                        });
                    }
                }
            }
        }

        return new AgentArchiveMetadata
        {
            HandleId = handleId,
            ParentHandleId = obj.GetNullableString("parentHandleId"),
            TargetAgentId = targetAgentId,
            StepId = obj.GetNullableString("stepId") ?? "",
            Intent = intent,
            PendingUserInput = obj.GetNullableString("pendingUserInput"),
            ConversationBoundary = (int)(obj["conversationBoundary"]?.GetValue<int>() ?? 0),
            ArchivedAt = DateTime.TryParse(obj.GetNullableString("archivedAt"), out var at) ? at : DateTime.UtcNow,
            Purpose = obj.GetNullableString("purpose"),
            DelegationTypeId = obj.GetNullableString("delegationTypeId"),
            ChildArchiveId = obj.GetNullableString("childArchiveId"),
            IsMainChannel = obj["isMainChannel"]?.GetValue<bool>() == true,
            Reports = reports,
        };
    }

    /// <summary>序列化句柄元数据列表为 JsonArray。</summary>
    public static JsonArray SerializeList(IEnumerable<AgentArchiveMetadata> metadata)
    {
        var arr = new JsonArray();
        foreach (var meta in metadata)
            arr.Add(Serialize(meta));
        return arr;
    }

    /// <summary>反序列化句柄元数据列表（容错跳过非法条目）。</summary>
    public static IReadOnlyList<AgentArchiveMetadata> DeserializeList(JsonArray? arr)
    {
        var result = new List<AgentArchiveMetadata>();
        if (arr is null)
            return result;
        foreach (var item in arr)
        {
            if (item is JsonObject obj && !string.IsNullOrEmpty(obj.GetNullableString("handleId")))
                result.Add(Deserialize(obj));
        }
        return result;
    }
}
