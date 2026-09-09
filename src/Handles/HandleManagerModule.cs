// 句柄管理器模块（HandleManagerModule）已废弃（I7 裁定：归档序列化/读档已迁 ArchiveManager）。
// 本文件内容 #if false 屏蔽，仅作历史参考。
#if false
using System.Text.Json.Nodes;

using Orange.Ams.Serialization;

namespace Orange.Ams.Handles;

/// <summary>
/// 句柄管理器模块（HandleManagerModule）——新框架模块（AgentOptions 必填，Q13b 裁定）。
/// Agent 持强类型属性 HandleManager（经模块访问管理器）。管理器为运行时句柄容器 + 归档元数据载体（句柄归档，S2）。
/// 归档序列化两部分（S2/IQ4b）：
///   1) handleSnapshots：存活句柄诊断快照（QB1-a 保留，诊断/校验用途，不参与重建；读档后管理器仍为空容器）。
///   2) agentArchiveMetadata + lastIdleSnapshot：agent 句柄归档元数据（读档重建子 agent 树的依据）。
/// </summary>
public sealed class HandleManagerModule : FrameworkModuleBase
{
    /// <summary>句柄管理器（agent 内全部句柄统一注册地 + 归档元数据载体）。</summary>
    public HandleManager Manager { get; } = new();

    /// <summary>无参构造（反射创建空壳 + 外部直接构造）。</summary>
    public HandleManagerModule()
    {
    }

    // ═══════════════════════════════════════════
    //  归档序列化（S2：句柄快照 + agent 归档元数据 + 空闲态快照）
    // ═══════════════════════════════════════════

    /// <inheritdoc />
    /// <remarks>
    /// 句柄为运行时对象不存档（Q13b）；快照只记录存活句柄的 id/类型/状态（诊断，QB1-a）。
    /// 归档元数据（agentArchiveMetadata/lastIdleSnapshot）独立于存活句柄持久化（IQ4）——
    /// 句柄"完成即销毁"不影响已归档元数据，读档据此重建子 agent 树（R4，S6 编排）。
    /// </remarks>
    protected override void WriteArchive(ArchiveWriter writer)
    {
        // a) 存活句柄诊断快照（保留既有行为，QB1-a）
        var snapshot = Manager.Enumerate();
        var arr = new JsonArray();
        foreach (var handle in snapshot)
        {
            arr.Add(new JsonObject
            {
                ["id"] = handle.HandleId,
                ["type"] = handle.GetType().Name,
                ["state"] = handle.State.ToString(),
            });
        }
        writer.Write("handleSnapshots", arr);

        // b) agent 归档元数据字典（子 agent 句柄元数据）
        var metas = new JsonArray();
        foreach (var meta in Manager.GetArchiveMetadatas())
        {
            metas.Add(SerializeMeta(meta));
        }
        writer.Write("agentArchiveMetadata", metas);

        // c) 空闲态预记录快照（单槽，可为 null）
        writer.Write("lastIdleSnapshot", Manager.TryGetLastIdleSnapshot() is { } idle ? SerializeMeta(idle) : null);
    }

    /// <inheritdoc />
    /// <remarks>
    /// 还原归档元数据字典与空闲态快照；读档后存活句柄容器 _handles 仍为空（由 S6 恢复编排重建注册）。
    /// </remarks>
    protected override void ReadArchive(ArchiveReader reader)
    {
        // b) 还原 agent 归档元数据字典
        if (reader.ReadArray("agentArchiveMetadata") is { } metasArr)
        {
            foreach (var node in metasArr)
            {
                if (node is not JsonObject obj)
                    continue;
                var meta = DeserializeMeta(obj);
                if (meta is not null)
                    Manager.RecordArchiveByHandleId(meta);
            }
        }

        // c) 还原空闲态快照
        if (reader.ReadObject("lastIdleSnapshot") is { } idleObj)
        {
            if (DeserializeMeta(idleObj) is { } idle)
                Manager.RecordIdleSnapshot(idle);
        }
    }

    /// <summary>序列化 AgentArchiveMetadata → JsonObject。</summary>
    private static JsonObject SerializeMeta(AgentArchiveMetadata meta)
    {
        return new JsonObject
        {
            ["handleId"] = meta.HandleId,
            ["targetAgentId"] = meta.TargetAgentId?.ToString(),
            ["readyToRetry"] = meta.ReadyToRetry,
            ["pendingUserInput"] = meta.PendingUserInput,
            ["conversationBoundary"] = meta.ConversationBoundary,
            ["archiveState"] = meta.ArchiveState.ToString(),
            ["archivedAt"] = meta.ArchivedAt.ToString("O"),
        };
    }

    /// <summary>反序列化 JsonObject → AgentArchiveMetadata（缺关键字段返回 null）。</summary>
    private static AgentArchiveMetadata? DeserializeMeta(JsonObject obj)
    {
        var handleId = obj["handleId"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(handleId))
            return null;

        Guid? targetAgentId = null;
        if (obj["targetAgentId"]?.GetValue<string>() is { } targetStr
            && Guid.TryParse(targetStr, out var parsedTarget))
        {
            targetAgentId = parsedTarget;
        }

        var archiveState = AgentArchiveState.IdleNoPending;
        if (obj["archiveState"]?.GetValue<string>() is { } stateStr
            && Enum.TryParse<AgentArchiveState>(stateStr, out var parsedState))
        {
            archiveState = parsedState;
        }

        var archivedAt = DateTime.UtcNow;
        if (obj["archivedAt"]?.GetValue<string>() is { } timeStr
            && DateTime.TryParse(timeStr, out var parsedTime))
        {
            archivedAt = parsedTime;
        }

        return new AgentArchiveMetadata
        {
            HandleId = handleId,
            TargetAgentId = targetAgentId,
            ReadyToRetry = obj["readyToRetry"]?.GetValue<bool>() ?? false,
            PendingUserInput = obj["pendingUserInput"]?.GetValue<string>(),
            ConversationBoundary = obj["conversationBoundary"]?.GetValue<int>() ?? 0,
            ArchiveState = archiveState,
            ArchivedAt = archivedAt,
        };
    }
}
#endif
