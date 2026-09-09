namespace Orange.Ams.Tools.BuiltIn;

using System.Text.Json;
using System.Text.Json.Nodes;

using Orange.Ams.Modules;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Serialization;

/// <summary>
/// 压缩工具集--4 个 ContextManagerRole 专用写入工具。
/// 经 ToolReflectionScanner.ScanType 注册。可见性由 ContextManagerRole.AllowedToolNames 白名单控制（Q5 决策 A）。
/// 运行时权限校验由 CompressionModule.RequireActiveContextMaintenanceContext 提供（Q3）。
/// </summary>
[ToolPackage("compression")]
public static class CompressionTools
{
    /// <summary>创建或更新压缩投影记录。action: replace_with_summary | replace_with_verbatim_critical_info | replace_with_empty | covered_by_anchor</summary>
    [ToolFunction("创建或更新压缩投影记录。action: replace_with_summary | replace_with_verbatim_critical_info | replace_with_empty | covered_by_anchor")]
    public static ToolResult UpsertCompressionProjection(
        [ToolParameter("目标 record 的 Id")] string recordId,
        [ToolParameter("压缩动作")] string action,
        [ToolParameter("替换文本（replace_with_summary/replace_with_verbatim_critical_info 时必填）")] string? content = null,
        [ToolParameter("锚点投影记录 Id（covered_by_anchor 时必填）")] string? anchorProjectionId = null,
        ToolCallContext context = null!)
    {
        try
        {
            var cm = context.Agent.GetModules<CompressionModule>().FirstOrDefault()
                ?? throw new InvalidOperationException("CompressionModule 未注册");
            var originRoleId = cm.RequireActiveContextMaintenanceContext();

            // 校验目标 record（需要找到 record 做 OwnerRoleId 校验）
            var convModule = context.Agent.Conversation!;
            ValidateRecordIds(convModule, cm, originRoleId, recordId);

            if (!TryParseAction(action, out var parsedAction))
                return ToolResult.Error(context.ToolCallId, $"action '{action}' 无效。允许值：replace_with_summary, replace_with_verbatim_critical_info, replace_with_empty, covered_by_anchor");

            var existed = cm.FindByRecordId(recordId) is not null;
            var proj = cm.Upsert(recordId, parsedAction, content, anchorProjectionId);
            return ToolResult.Success(context.ToolCallId, $$"""{"status":"success","operation":"{{(existed ? "updated" : "created")}}","projectionId":"{{proj.ProjectionId}}","recordId":"{{proj.TargetRecordId}}","action":"{{proj.Action}}"}""");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>删除压缩投影记录。支持按 recordId 或 projectionId 删除。</summary>
    [ToolFunction("删除压缩投影记录。支持按 recordId 或 projectionId 删除。")]
    public static ToolResult DeleteCompressionProjection(
        [ToolParameter("目标 record Id 或投影记录 Id")] string recordIdOrProjectionId,
        ToolCallContext context = null!)
    {
        try
        {
            var cm = context.Agent.GetModules<CompressionModule>().FirstOrDefault()
                ?? throw new InvalidOperationException("CompressionModule 未注册");
            cm.RequireActiveContextMaintenanceContext();

            var deleted = cm.Delete(recordIdOrProjectionId);
            return deleted
                ? ToolResult.Success(context.ToolCallId, """{"deleted":true}""")
                : ToolResult.Error(context.ToolCallId, $"未找到压缩投影记录或 record：{recordIdOrProjectionId}");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>创建或更新硬信息。content 格式：来源: "内容"</summary>
    [ToolFunction("创建或更新硬信息。content 必须采用 来源: \"内容\" 的引号格式，desc 说明含义/用途/保留原因/注意事项。")]
    public static ToolResult UpsertHardInfo(
        [ToolParameter("硬信息内容（格式：来源: \"内容\"）")] string content,
        [ToolParameter("硬信息说明（含义、用途、保留原因和注意事项）")] string desc,
        [ToolParameter("硬信息 Id（更新时提供，新建时留空）")] string? hardInfoId = null,
        [ToolParameter("可选分类标签")] string? kind = null,
        ToolCallContext context = null!)
    {
        try
        {
            var cm = context.Agent.GetModules<CompressionModule>().FirstOrDefault()
                ?? throw new InvalidOperationException("CompressionModule 未注册");
            cm.RequireActiveContextMaintenanceContext();

            var htm = context.Agent.GetModules<HardInfoTableModule>().FirstOrDefault()
                ?? throw new InvalidOperationException("HardInfoTableModule 未注册");

            var entry = htm.Upsert(hardInfoId, content, desc, kind);
            return ToolResult.Success(context.ToolCallId,
                $$"""{"status":"success","hardInfoId":"{{entry.HardInfoId}}","kind":"{{entry.Kind}}","content":"{{entry.Content}}"}""");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>删除硬信息。</summary>
    [ToolFunction("按 hardInfoId 删除硬信息。")]
    public static ToolResult DeleteHardInfo(
        [ToolParameter("硬信息 Id")] string hardInfoId,
        ToolCallContext context = null!)
    {
        try
        {
            var cm = context.Agent.GetModules<CompressionModule>().FirstOrDefault()
                ?? throw new InvalidOperationException("CompressionModule 未注册");
            cm.RequireActiveContextMaintenanceContext();

            var htm = context.Agent.GetModules<HardInfoTableModule>().FirstOrDefault()
                ?? throw new InvalidOperationException("HardInfoTableModule 未注册");

            return htm.Delete(hardInfoId)
                ? ToolResult.Success(context.ToolCallId, """{"deleted":true}""")
                : ToolResult.Error(context.ToolCallId, $"硬信息 '{hardInfoId}' 不存在");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    // ===== 直接删除 =====

    /// <summary>直接从对话历史中删除指定条目（非投影，不可恢复）。删除时自动清理该条目的投影（含锚点级联）。</summary>
    [ToolFunction("直接从对话历史中删除指定条目（非投影，不可恢复）。删除时自动清理该条目的投影（含锚点级联）。")]
    public static ToolResult DirectDeleteEntry(
        [ToolParameter("要删除的 record Id")] string recordId,
        ToolCallContext context = null!)
    {
        try
        {
            var cm = context.Agent.GetModules<CompressionModule>().FirstOrDefault()
                ?? throw new InvalidOperationException("CompressionModule 未注册");
            var originRoleId = cm.RequireActiveContextMaintenanceContext();

            // 校验目标 record 的 OwnerRoleId
            var convModule = context.Agent.Conversation!;
            ValidateRecordIds(convModule, cm, originRoleId, recordId);

            var deleted = cm.DirectDelete(recordId);
            return deleted
                ? ToolResult.Success(context.ToolCallId, $$"""{"deleted":true,"recordId":"{{recordId}}"}""")
                : ToolResult.Error(context.ToolCallId, $"未找到 record：{recordId}");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    // ===== 批量覆盖 Tool 记录 + 语义日志 =====

    /// <summary>用锚点覆盖一组 tool 调用记录。创建锚点投影+覆盖投影+语义日志。toolCallRecordIds 与 semantics 一一对应，ToolResultRecord 自动覆盖。</summary>
    [ToolFunction("用锚点覆盖一组 tool 调用记录。创建锚点投影+覆盖投影+语义日志。toolCallRecordIds 与 semantics 一一对应，ToolResultRecord 自动覆盖。")]
    public static ToolResult CoverToolRecordsWithAnchor(
        [ToolParameter("锚点 AssistantRecord Id")] string anchorRecordId,
        [ToolParameter("摘要文本（替换锚点内容）")] string summary,
        [ToolParameter("被覆盖 tool call recordId 列表")] List<string> toolCallRecordIds,
        [ToolParameter("语义描述列表（与 toolCallRecordIds 一一对应）")] List<string> semantics,
        [ToolParameter("其他被覆盖 recordId 列表（中间 Assistant 消息，无语义描述）")] List<string>? otherCoveredRecordIds = null,
        ToolCallContext context = null!)
    {
        try
        {
            var cm = context.Agent.GetModules<CompressionModule>().FirstOrDefault()
                ?? throw new InvalidOperationException("CompressionModule 未注册");
            var originRoleId = cm.RequireActiveContextMaintenanceContext();

            // 校验所有目标 record 的 OwnerRoleId
            var convModule = context.Agent.Conversation!;
            ValidateRecordIds(convModule, cm, originRoleId, anchorRecordId);
            foreach (var callId in toolCallRecordIds)
                ValidateRecordIds(convModule, cm, originRoleId, callId);
            if (otherCoveredRecordIds is not null)
            {
                foreach (var rid in otherCoveredRecordIds)
                    ValidateRecordIds(convModule, cm, originRoleId, rid);
            }

            var proj = cm.CoverToolRecords(anchorRecordId, summary, toolCallRecordIds, semantics, otherCoveredRecordIds);
            return ToolResult.Success(context.ToolCallId,
                $$"""{"status":"success","projectionId":"{{proj.ProjectionId}}","anchorRecordId":"{{anchorRecordId}}","coveredToolCallCount":{{toolCallRecordIds.Count}},"otherCoveredCount":{{otherCoveredRecordIds?.Count ?? 0}}}""");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    // ===== 语义日志编辑 =====

    /// <summary>向锚点的语义日志添加新条目。</summary>
    [ToolFunction("向锚点的语义日志添加新条目。position 为 null 时追加到末尾。")]
    public static ToolResult AddSemanticLogEntry(
        [ToolParameter("锚点投影 Id")] string anchorProjectionId,
        [ToolParameter("语义描述")] string semantic,
        [ToolParameter("插入位置（null 表示追加到末尾）")] int? position = null,
        ToolCallContext context = null!)
    {
        try
        {
            var cm = context.Agent.GetModules<CompressionModule>().FirstOrDefault()
                ?? throw new InvalidOperationException("CompressionModule 未注册");
            cm.RequireActiveContextMaintenanceContext();

            cm.AddSemanticEntry(anchorProjectionId, semantic, position);
            return ToolResult.Success(context.ToolCallId, """{"status":"success","action":"added"}""");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>从锚点的语义日志中删除指定索引的条目。</summary>
    [ToolFunction("从锚点的语义日志中删除指定索引的条目。")]
    public static ToolResult DeleteSemanticLogEntry(
        [ToolParameter("锚点投影 Id")] string anchorProjectionId,
        [ToolParameter("要删除的条目索引")] int index,
        ToolCallContext context = null!)
    {
        try
        {
            var cm = context.Agent.GetModules<CompressionModule>().FirstOrDefault()
                ?? throw new InvalidOperationException("CompressionModule 未注册");
            cm.RequireActiveContextMaintenanceContext();

            cm.DeleteSemanticEntry(anchorProjectionId, index);
            return ToolResult.Success(context.ToolCallId, """{"status":"success","action":"deleted"}""");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>更新锚点语义日志中指定索引的条目。</summary>
    [ToolFunction("更新锚点语义日志中指定索引的条目。")]
    public static ToolResult UpdateSemanticLogEntry(
        [ToolParameter("锚点投影 Id")] string anchorProjectionId,
        [ToolParameter("要更新的条目索引")] int index,
        [ToolParameter("新的语义描述")] string newSemantic,
        ToolCallContext context = null!)
    {
        try
        {
            var cm = context.Agent.GetModules<CompressionModule>().FirstOrDefault()
                ?? throw new InvalidOperationException("CompressionModule 未注册");
            cm.RequireActiveContextMaintenanceContext();

            cm.UpdateSemanticEntry(anchorProjectionId, index, newSemantic);
            return ToolResult.Success(context.ToolCallId, """{"status":"success","action":"updated"}""");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    // ===== 汇报内容压缩 =====

    /// <summary>列出所有已完成汇报（HasReport=true）的委托后端模块，返回汇报内容和压缩状态。</summary>
    [ToolFunction("列出所有已完成汇报的委托后端模块。返回 delegationId/delegationTypeId/reportTypeId/reportJson/childArchiveId/reportContentState。reportContentState: None|Deleted|Overwritten。排除 HasReport=false（正在运行）的后端。")]
    public static ToolResult ListCompletedReports(
        ToolCallContext context = null!)
    {
        try
        {
            var cm = context.Agent.GetModules<CompressionModule>().FirstOrDefault()
                ?? throw new InvalidOperationException("CompressionModule 未注册");
            cm.RequireActiveContextMaintenanceContext();

            var backends = context.Agent.DelegationHandler!.GetBackends();
            var reports = backends
                .Where(b => b.HasReport)
                .Select(b => new
                {
                    delegationId = b.DelegationId,
                    delegationTypeId = b.DelegationTypeId,
                    reportTypeId = b.ReportTypeId,
                    reportJson = b.ReportJson,
                    childArchiveId = b.ChildArchiveId,
                    reportContentState = b.ReportContentState.ToString(),
                    reportSummaryHint = b.ReportSummaryHint,
                })
                .ToArray();

            // 键名剥离：结构一致（≥5 个）的汇报对象合并为 {keys, values} 大对象，减少重复键名占用的文本
            var stripped = KeyStripper.Strip(JsonSerializer.SerializeToNode(reports) as JsonArray ?? new JsonArray());
            var json = JsonSerializer.Serialize(new { reports = stripped });
            return ToolResult.Success(context.ToolCallId, json);
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>删除指定委托的汇报内容（标记为已压缩）。删除后上下文只保留元信息标记，不注入汇报原文。ReportJson 数据保留可恢复。已覆盖（Overwritten）的汇报不能删除。</summary>
    [ToolFunction("删除指定委托的汇报内容（标记为已压缩）。删除后上下文只保留元信息标记。删除前应用 UpsertHardInfo 记录关键结论。已覆盖（Overwritten）的汇报不能删除。")]
    public static ToolResult DeleteReportContent(
        [ToolParameter("委托 Id")] string delegationId,
        ToolCallContext context = null!)
    {
        try
        {
            var cm = context.Agent.GetModules<CompressionModule>().FirstOrDefault()
                ?? throw new InvalidOperationException("CompressionModule 未注册");
            cm.RequireActiveContextMaintenanceContext();

            var backends = context.Agent.DelegationHandler!.GetBackends();
            var backend = backends.FirstOrDefault(b => b.DelegationId == delegationId)
                ?? throw new InvalidOperationException($"未找到 DelegationId='{delegationId}' 的后端模块");

            if (!backend.HasReport)
                throw new InvalidOperationException($"委托 '{delegationId}' 尚未提交汇报（HasReport=false），不能删除汇报内容");

            // 互斥：已覆盖的汇报不能删除（I5 裁定，工具层校验）
            if (backend.ReportContentState == ReportContentState.Overwritten)
                return ToolResult.Error(context.ToolCallId,
                    $"委托 '{delegationId}' 的汇报内容已被覆盖（Overwritten），不能再删除。");

            if (backend.ReportContentState == ReportContentState.Deleted)
                return ToolResult.Success(context.ToolCallId,
                    $$"""{"status":"already_deleted","delegationId":"{{delegationId}}"}""");

            backend.MarkReportContentDeleted();
            return ToolResult.Success(context.ToolCallId,
                $$"""{"status":"success","delegationId":"{{delegationId}}","reportTypeId":"{{backend.ReportTypeId}}"}""");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>覆盖指定委托的汇报内容为摘要（标记为已覆盖）。传入总结后的汇报 JSON 直接替换原文。已删除（Deleted）的汇报不能覆盖。</summary>
    [ToolFunction("覆盖指定委托的汇报内容为摘要。传入总结后的汇报 JSON（delegationId + summarizedReportJson）直接替换原文，可附 summaryHint 说明压缩原因。已删除（Deleted）的汇报不能覆盖。")]
    public static ToolResult OverwriteReportContent(
        [ToolParameter("委托 Id")] string delegationId,
        [ToolParameter("总结后的汇报内容（JSON）")] string summarizedReportJson,
        [ToolParameter("压缩说明（可选）")] string? summaryHint = null,
        ToolCallContext context = null!)
    {
        try
        {
            var cm = context.Agent.GetModules<CompressionModule>().FirstOrDefault()
                ?? throw new InvalidOperationException("CompressionModule 未注册");
            cm.RequireActiveContextMaintenanceContext();

            var backends = context.Agent.DelegationHandler!.GetBackends();
            var backend = backends.FirstOrDefault(b => b.DelegationId == delegationId)
                ?? throw new InvalidOperationException($"未找到 DelegationId='{delegationId}' 的后端模块");

            if (!backend.HasReport)
                throw new InvalidOperationException($"委托 '{delegationId}' 尚未提交汇报（HasReport=false），不能覆盖汇报内容");

            if (string.IsNullOrWhiteSpace(summarizedReportJson))
                throw new InvalidOperationException("summarizedReportJson 不能为空。");

            // 互斥：已删除的汇报不能覆盖
            if (backend.ReportContentState == ReportContentState.Deleted)
                return ToolResult.Error(context.ToolCallId,
                    $"委托 '{delegationId}' 的汇报内容已被删除（Deleted），不能再覆盖。");

            if (backend.ReportContentState == ReportContentState.Overwritten)
                return ToolResult.Success(context.ToolCallId,
                    $$"""{"status":"already_overwritten","delegationId":"{{delegationId}}"}""");

            backend.OverwriteReportContent(summarizedReportJson, summaryHint);
            return ToolResult.Success(context.ToolCallId,
                $$"""{"status":"success","delegationId":"{{delegationId}}","reportTypeId":"{{backend.ReportTypeId}}","reportContentState":"Overwritten"}""");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    private static bool TryParseAction(string action, out CompressionProjectionAction parsed)
    {
        parsed = action switch
        {
            "replace_with_summary" => CompressionProjectionAction.ReplaceWithSummary,
            "replace_with_verbatim_critical_info" => CompressionProjectionAction.ReplaceWithVerbatimCriticalInfo,
            "replace_with_empty" => CompressionProjectionAction.ReplaceWithEmpty,
            "covered_by_anchor" => CompressionProjectionAction.CoveredByAnchor,
            _ => default
        };
        return action is "replace_with_summary" or "replace_with_verbatim_critical_info" or "replace_with_empty" or "covered_by_anchor";
    }

    private static ConversationRecord? FindRecordById(ConversationModule convModule, string recordId)
    {
        foreach (var entry in convModule.Entries)
        {
            if (entry is ParseResultEntry parseEntry)
            {
                if (parseEntry.AssistantRecord?.Id == recordId)
                    return parseEntry.AssistantRecord;
                foreach (var (call, result) in parseEntry.GetToolRecords())
                {
                    if (call.Id == recordId) return call;
                    if (result?.Id == recordId) return result;
                }
            }
            else if (entry is UserInputEntry ue && ue.Record.Id == recordId)
            {
                return ue.Record;
            }
        }
        return null;
    }

    /// <summary>校验单个 recordId 对应 record 的 OwnerRoleId 是否允许压缩。</summary>
    private static void ValidateRecordIds(ConversationModule convModule, CompressionModule cm,
        string originRoleId, string recordId)
    {
        var record = FindRecordById(convModule, recordId);
        if (record is not null)
            cm.ValidateCompressionTarget(record, originRoleId);
    }
}
