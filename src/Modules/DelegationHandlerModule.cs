using System.Text;

using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Handles;
using Orange.Ams.Systems;

namespace Orange.Ams;

/// <summary>
/// 委托处理模块——父 Agent 侧框架模块，委托门户（R3 裁定，口语别名"委托句柄模块"）。
/// 角色改写：从"委托后端管理容器 + 工厂入口"改为**门户**——句柄列表（二态：句柄引用 ∪ 句柄元数据）从
/// [agent 任务](../Handles/CONTEXT.md)（AT）获取引用，作为句柄 / 句柄元数据 / 子 agent 向父 agent 暴露的门户。
/// 保留**委托发起门户**职责（SubmitDelegation 协调入口：协调句柄申请 + 委托后端服务创建 + 归档管理器登记元数据），
/// 不再持有后端字典（原 _backends/_byChildAgentId/_byChildArchiveId 随委托后端搬家而移除，I8 实时投影）。
/// 模块类后端（InternalDelegationBackend/GrillBackend，保持模块形态，Q11）仍经 <see cref="CreateBackend"/> 创建。
/// 嵌套委托不经此模块管理（由发起服务自管，Q12b）。
/// 实现 <see cref="IContextContributor"/>（R10，S20）：向父 agent 上下文贡献服务类委托的**汇报**
/// （ContextInjectionEntry tag="delegation-report"，与模块类呈现一致）+ **句柄元数据**（子句柄一览，
/// 供父 agent 读档后定位子 agent、决定 LoadAgentArchive 唤醒）。优先级 130 与模块类 DelegationBackendModule 一致。
/// </summary>
[ContextContributor(130)]
public sealed class DelegationHandlerModule : FrameworkModuleBase, IContextContributor
{
    /// <summary>
    /// 委托发起协调入口（I9a 流程）——解析服务类型 → AT 申请句柄 → 创建服务注入句柄+request →
    /// 归档管理器登记元数据（含委托作用）→ fire-and-forget 启动。
    /// 服务类后端（SubAgent/McpEnhanced/PhasedPlanning/ProjectPlanner/TestProjectPlanner）走此路径；
    /// 模块类后端（InternalDelegation）回落 <see cref="CreateBackend"/> 模块路径。
    /// </summary>
    /// <param name="def">委托类型定义。</param>
    /// <param name="delegationJson">委托 JSON 内容。</param>
    /// <param name="layerId">委托所属 layer 标识（可选）。</param>
    /// <param name="purpose">委托作用（实例级用途描述，可空）——仅记录进句柄元数据，对子 agent 不可见。</param>
    /// <param name="useGrill">是否启用 grill 对齐流程（默认 false）。</param>
    /// <param name="toolCallId">发起委托的工具调用 ID（可选）。</param>
    /// <param name="skillIds">要预装到子 Agent 的 Skill ID 列表（可选）。</param>
    /// <returns>委托句柄（发起者 await ReportTask 获取汇报）。</returns>
    internal AgentHandle SubmitDelegation(
        DelegationDefinition def, string delegationJson, string? layerId, string? purpose,
        bool useGrill = false, string? toolCallId = null, string[]? skillIds = null,
        Guid? targetAgentId = null, string? targetRoleId = null)
    {
        ArgumentNullException.ThrowIfNull(def);
        ArgumentNullException.ThrowIfNull(delegationJson);

        // 主通道分流（I4，参数驱动，2026-08-24）：目标参数非空 = 主 agent 间委托，绕过类型后端解析。
        if (targetAgentId is not null || !string.IsNullOrEmpty(targetRoleId))
            return SubmitMainAgentDelegation(def, delegationJson, layerId, purpose, useGrill, toolCallId, targetAgentId, targetRoleId);

        var backendDef = BackendDefinitionRegistry.Get(def.BackendDefinitionId)
            ?? throw new InvalidOperationException($"后端定义 '{def.BackendDefinitionId}' 未注册");
        var backendConfig = BackendConfigResolver.Resolve(def.BackendDefinitionId, def.BackendConfigJson);
        var delegationId = Guid.NewGuid().ToString("N");

        var request = new DelegationRequest
        {
            DelegationJson = delegationJson,
            LayerId = layerId,
            UseGrill = useGrill,
            ToolCallId = toolCallId,
            SkillIds = skillIds,
        };

        // 服务类后端（创建子 agent 的委托后端）
        var service = backendDef.CreateDelegationService(Owner!, delegationId, def.TypeId, backendConfig, request);
        if (service is not null)
        {
            var handle = Owner!.AgentTask!.CreateAgentHandle(Owner.MainHandle!, delegationId, service);
            service.SetHandle(handle);

            // 归档管理器登记句柄元数据（含委托作用；子 agent/归档 ID 由服务执行后回填）
            RegisterHandleMetadata(handle, def.TypeId, purpose);

            // fire-and-forget 启动服务执行
            _ = Task.Run(async () =>
            {
                try
                {
                    await service.ExecuteAsync(handle).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    if (!handle.ReportTask.IsCompleted)
                        handle.SetException(ex);
                }
            });

            return handle;
        }

        // 模块类后端（InternalDelegationBackend，保持模块形态）
        return CreateBackend(def, delegationJson, layerId, useGrill, toolCallId, skillIds).Handle;
    }

    /// <summary>
    /// 主通道委托发起（I4，2026-08-24）——创建主 agent 间委托服务 + 句柄 + 登记元数据 + fire-and-forget 启动。
    /// 受理型语义：服务 ExecuteAsync 立即 SetReport("已受理")，最终成果经 MainAgentReportRouter 异步路由回发起方。
    /// </summary>
    private AgentHandle SubmitMainAgentDelegation(
        DelegationDefinition def, string delegationJson, string? layerId, string? purpose,
        bool useGrill, string? toolCallId, Guid? targetAgentId, string? targetRoleId)
    {
        var delegationId = Guid.NewGuid().ToString("N");
        var request = new DelegationRequest
        {
            DelegationJson = delegationJson,
            LayerId = layerId,
            UseGrill = useGrill,
            ToolCallId = toolCallId,
        };

        var service = new MainAgentDelegationService(Owner!, delegationId, def.TypeId, request, targetAgentId, targetRoleId);
        var handle = Owner!.AgentTask!.CreateAgentHandle(Owner.MainHandle!, delegationId, service);
        service.SetHandle(handle);

        RegisterHandleMetadata(handle, def.TypeId, purpose);

        _ = Task.Run(async () =>
        {
            try
            {
                await service.ExecuteAsync(handle).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (!handle.ReportTask.IsCompleted)
                    handle.SetException(ex);
            }
        });

        return handle;
    }

    /// <summary>
    /// 登记句柄元数据到归档管理器（委托发起协调入口调用）。
    /// ParentHandleId = 发起 agent 主句柄 Id；Purpose = 委托作用；TargetAgentId/ChildArchiveId 由服务执行后回填。
    /// </summary>
    private void RegisterHandleMetadata(AgentHandle handle, string delegationTypeId, string? purpose)
    {
        var archiveManager = Owner!.AgentTask?.ArchiveManager;
        if (archiveManager is null)
            return;

        var existing = archiveManager.Find(handle.HandleId);
        archiveManager.Register(new AgentArchiveMetadata
        {
            HandleId = handle.HandleId,
            ParentHandleId = Owner.MainHandle?.HandleId,
            TargetAgentId = null,
            Intent = ArchiveIntent.StopTerminate,
            Purpose = purpose,
            DelegationTypeId = delegationTypeId,
            ChildArchiveId = null,
            Reports = existing?.Reports ?? new(),
        });
    }

    /// <summary>
    /// 创建模块类委托后端（InternalDelegationBackend）——经 DelegationBackendFactory 创建后端模块+句柄。
    /// 服务类后端不走此路径（走 <see cref="SubmitDelegation"/>）。
    /// </summary>
    internal (AgentHandle Handle, DelegationBackendModule Backend) CreateBackend(
        DelegationDefinition def, string delegationJson, string? layerId, bool useGrill = false,
        string? toolCallId = null, string[]? skillIds = null)
    {
        ArgumentNullException.ThrowIfNull(def);
        ArgumentNullException.ThrowIfNull(delegationJson);
        return DelegationBackendFactory.CreateBackend(Owner!, def, delegationJson, layerId, useGrill, toolCallId, skillIds);
    }

    /// <summary>
    /// 获取本 agent 的模块类后端模块快照（实时投影——从 agent 模块遍历，不缓存）。
    /// 服务类委托后端不再注册为模块（由 AT 持有服务），故不在其中。
    /// </summary>
    public IReadOnlyList<DelegationBackendModule> GetBackends()
    {
        return Owner?.AllModules.OfType<DelegationBackendModule>().ToList()
            ?? new List<DelegationBackendModule>();
    }

    // ═══════════════════════════════════════════════════════════
    //  上下文贡献（R10，S20：贡献汇报 + 句柄元数据）
    // ═══════════════════════════════════════════════════════════

    /// <summary>
    /// 构建上下文（R10，S20）——向 "delegation" section 注入两类内容：
    /// 1. **服务类委托汇报**：遍历子句柄元数据，从句柄元数据的汇报列表（meta.Reports）逐条注入汇报条目
    ///    （ContextInjectionEntry tag="delegation-report"，呈现与模块类 DelegationBackendModule 一致）。
    /// 2. **句柄元数据一览**：经归档管理器取子句柄元数据列表（DelegationTypeId/ChildArchiveId/子 agent 短 ID/汇报状态），
    ///    供父 agent 读档后定位子 agent、决定 LoadAgentArchive 唤醒谁。
    /// 模块类委托（InternalDelegation/Grill）汇报仍由 DelegationBackendModule.Build() 注入，本门户不重复。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        var archiveManager = Owner?.AgentTask?.ArchiveManager;
        if (archiveManager is null || Owner?.MainHandle is null)
            return operations;

        var childMetas = archiveManager.GetChildren(Owner.MainHandle.HandleId);

        // 读档重审 2026-08-22：汇报注入改从句柄元数据的汇报列表读（不依赖 AT 句柄树、不反查子 agent）。
        // 汇报权威在父侧句柄元数据（meta.Reports），逐条全部注入（汇报历史链，读档/重启后旧汇报保持注入）。
        foreach (var meta in childMetas)
        {
            foreach (var report in meta.Reports)
            {
                var buildId = Guid.NewGuid().ToString("N");
                var sb = new StringBuilder();
                AppendReportBody(sb, meta, report);

                var record = new UserRecord(
                    Guid.NewGuid().ToString("N"),
                    sb.ToString(),
                    DateTime.UtcNow,
                    report.OwnerRoleId ?? "");
                var entry = new ContextInjectionEntry(buildId + "#report-entry", record, "delegation-report");
                operations.Add(new InjectOperation("delegation", entry));
            }
        }

        // 句柄元数据一览（子句柄列表；含活跃句柄 + 已归档元数据，遍历同一元数据来源）
        if (childMetas.Count > 0)
        {
            var buildId = Guid.NewGuid().ToString("N");
            var sb = new StringBuilder();
            AppendHandleMetadataBody(sb, childMetas);

            var record = new UserRecord(
                Guid.NewGuid().ToString("N"),
                sb.ToString(),
                DateTime.UtcNow,
                Owner?.Role?.RoleId ?? "");
            var entry = new ContextInjectionEntry(buildId + "#handle-meta-entry", record, null);
            operations.Add(new InjectOperation("delegation", entry));
        }

        return operations;
    }

    /// <summary>追加汇报正文（呈现与模块类 DelegationBackendModule.Build 一致：委托类型/汇报类型/汇报内容/子 agent 归档 ID + 唤醒提示）。</summary>
    private static void AppendReportBody(StringBuilder sb, AgentArchiveMetadata meta, ReportEntry report)
    {
        sb.AppendLine("## 委托汇报");
        sb.AppendLine($"委托类型: {meta.DelegationTypeId ?? "(未知)"}");
        sb.AppendLine($"汇报类型: {report.ReportTypeId}");
        sb.AppendLine("汇报内容:");
        sb.AppendLine(report.ReportJson);
        if (!string.IsNullOrEmpty(meta.ChildArchiveId))
        {
            sb.AppendLine();
            sb.AppendLine($"子 Agent 归档 ID: {meta.ChildArchiveId}");
            sb.AppendLine("（如需让该子 Agent 继续工作，可用 LoadAgentArchive 工具按此归档 ID 唤醒）");
        }
    }

    /// <summary>追加句柄元数据一览正文（DelegationTypeId/目标短 ID/汇报状态/ChildArchiveId）。主通道委托与子 agent 委托分开展示（L4 修复）。</summary>
    private static void AppendHandleMetadataBody(StringBuilder sb, IReadOnlyList<AgentArchiveMetadata> childMetas)
    {
        sb.AppendLine("## 子 Agent 句柄一览");
        var hasMainChannel = false;
        foreach (var meta in childMetas)
        {
            if (meta.IsMainChannel)
            {
                // 主通道受理句柄：目标 = 同级主 agent（非子 agent），状态 = 已受理/已汇报
                hasMainChannel = true;
                var targetShort = meta.TargetAgentId is Guid tid && tid != Guid.Empty
                    ? tid.ToString("N")[..8]
                    : "(未知)";
                var mainState = meta.Reports.Count > 0
                    ? $"已汇报 ({meta.Reports.Count} 条)"
                    : "已受理（进行中）";
                sb.AppendLine($"- 主 agent 委托: {meta.DelegationTypeId ?? "(未知)"} | 目标主 agent: {targetShort} | 状态: {mainState}");
                continue;
            }

            var childShort = meta.TargetAgentId is Guid cid && cid != Guid.Empty
                ? cid.ToString("N")[..8]
                : "(未创建)";
            var reportState = string.IsNullOrEmpty(meta.ChildArchiveId)
                ? "进行中"
                : $"已归档 ({meta.ChildArchiveId})";
            sb.AppendLine($"- 委托类型: {meta.DelegationTypeId ?? "(未知)"} | 子 Agent: {childShort} | 状态: {reportState}");
        }
        sb.AppendLine();
        if (hasMainChannel)
            sb.AppendLine("（主 agent 委托的成果经目标主 agent SubmitReport 异步注入；如需继续可再次 SubmitDelegation 投递该目标主 agent）");
        sb.AppendLine("（如需让已归档子 Agent 继续工作，可用 LoadAgentArchive 工具按归档 ID 唤醒）");
    }

    /// <summary>
    /// 获取本 agent 发起的活跃委托句柄（实时投影，I8 裁定 a——门户不缓存，实时从 AT 句柄树字典查询）。
    /// 仅含直接子委托句柄（挂在本 agent 主句柄下的 agent 句柄），不含嵌套委托（嵌套由发起服务自管）。
    /// </summary>
    public IReadOnlyList<AgentHandle> GetActiveDelegationHandles()
    {
        if (Owner?.MainHandle is null || Owner.AgentTask is null)
            return Array.Empty<AgentHandle>();
        return Owner.AgentTask.Handles.GetChildren<AgentHandle>(Owner.MainHandle);
    }

    /// <summary>
    /// 查找当前 role 对应的活跃内部委托后端（遍历本 agent 的 InternalDelegationBackendModule）。
    /// </summary>
    internal InternalDelegationBackendModule? FindActiveInternalBackend(string currentRoleId)
    {
        InternalDelegationBackendModule? result = null;
        foreach (var backend in Owner!.GetModules<InternalDelegationBackendModule>())
        {
            if (backend.TargetRoleId == currentRoleId && !backend.HasReport)
                result = backend;
        }
        return result;
    }

    /// <summary>检查是否有任何活跃的内部委托后端（不限 TargetRoleId）。</summary>
    internal bool HasActiveInternalDelegation()
    {
        foreach (var backend in Owner!.GetModules<InternalDelegationBackendModule>())
        {
            if (backend.IsActive && !backend.HasReport)
                return true;
        }
        return false;
    }

    /// <inheritdoc />
}
