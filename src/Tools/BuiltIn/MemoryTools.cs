namespace Orange.Ams.Tools.BuiltIn;

using System.Text.Json;
using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Modules;

/// <summary>
/// 记忆工具集--记忆系统 7 工具。
/// 写工具（CreateLogMemory/CreateMemoryAnchor/DeleteMemoryAnchor/CommitMemory）仅上下文管理者可用（经 RequireActiveContextMaintenanceContext 校验）；
/// 读工具（ListMemories/ReadMemory/UnloadMemory）全局可用（白名单控制分布）。
/// 经 ToolReflectionScanner.ScanType 注册。可见性由各 Role AllowedToolNames 白名单控制。
/// </summary>
[ToolPackage("memory")]
public static class MemoryTools
{
    /// <summary>取 CompressionModule（不存在抛异常）。</summary>
    private static CompressionModule GetCompressionModule(Agent agent)
        => agent.GetModules<CompressionModule>().FirstOrDefault()
            ?? throw new InvalidOperationException("CompressionModule 未注册");

    /// <summary>记忆根目录（{workspaceRoot}/.ams/memory）。</summary>
    private static string MemoryRootOf(Agent agent)
        => MemoryFileService.FromWorkspace(agent.Config?.WorkspaceRoot ?? "").Root;

    /// <summary>按 memoryId 查找已注册 MemoryModule。</summary>
    private static MemoryModule? FindMemoryModule(Agent agent, string memoryId)
        => agent.GetModules<MemoryModule>().FirstOrDefault(m => m.MemoryId == memoryId);

    /// <summary>在 ConversationModule 中按 recordId 查找对话记录（CreateMemoryAnchor 存在性校验用）。</summary>
    private static ConversationRecord? FindRecordById(ConversationModule? convModule, string recordId)
    {
        if (convModule is null) return null;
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
            else if (entry is UserInputEntry uie && uie.Record.Id == recordId)
            {
                return uie.Record;
            }
        }
        return null;
    }

    // ═══════════════════════════════════════════
    //  上下文管理者专属写工具
    // ═══════════════════════════════════════════

    /// <summary>生成日志记忆。标题+四要素，各 ≤100 字总量 ≤400 字。创建记忆模块+日志 json+更新 index。</summary>
    [ToolFunction("生成日志记忆。标题 + 需求/实现/过程/结果四要素（各 ≤100 字，总量 ≤400 字）。创建记忆模块 + 日志 json + 更新 index。")]
    public static ToolResult CreateLogMemory(
        [ToolParameter("记忆标题")] string title,
        [ToolParameter("需求（≤100 字）")] string requirement,
        [ToolParameter("实现（≤100 字）")] string implementation,
        [ToolParameter("过程（≤100 字）")] string process,
        [ToolParameter("结果（≤100 字）")] string result,
        ToolCallContext context = null!)
    {
        try
        {
            var cm = GetCompressionModule(context.Agent);
            cm.RequireActiveContextMaintenanceContext();          // 1. 权限校验

            var memoryId = Guid.NewGuid().ToString("N");           // 2. 生成 ID
            var memoryRoot = MemoryRootOf(context.Agent);          //    记忆根目录

            var svc = MemoryFileService.FromWorkspace(context.Agent.Config?.WorkspaceRoot ?? "");
            svc.EnsureMemoryRoot();
            svc.WriteLogMemory(memoryId, title, requirement, implementation, process, result); // 3. 落盘

            var module = new MemoryModule(memoryId, memoryRoot, title);   // 4. 建模块（未提交）
            module.Register(context.Agent);
            context.Agent.ContextManager!.RegisterContributor(module);

            var json = JsonSerializer.Serialize(new { memoryId, title, status = "created" }, ToolResult.ResultJsonOptions);
            return ToolResult.Success(context.ToolCallId, json);
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>
    /// 生成记忆锚点。参数 = 对话历史条目 recordIds + 概括文本 summary（单段整体概括）。
    /// 在工作记忆（{memoryId}.md）追加一个锚点区块，标记 recordIds 为待删除；不创建压缩投影。
    /// 每个对话历史条目只能被覆盖一次，重复覆盖报错。
    /// </summary>
    [ToolFunction("生成记忆锚点。参数 = 对话历史条目 recordIds + 概括文本 summary。在工作记忆追加锚点并标记覆盖记录待删除（不创建压缩投影）。每个对话历史条目只能被覆盖一次，重复覆盖会报错。")]
    public static ToolResult CreateMemoryAnchor(
        [ToolParameter("记忆 Id")] string memoryId,
        [ToolParameter("被覆盖的对话历史条目 recordId 列表")] List<string> recordIds,
        [ToolParameter("概括文本（单段整体概括）")] string summary,
        ToolCallContext context = null!)
    {
        try
        {
            var cm = GetCompressionModule(context.Agent);
            cm.RequireActiveContextMaintenanceContext();          // 1. 权限

            var module = FindMemoryModule(context.Agent, memoryId) // 2. 校验存在
                ?? throw new InvalidOperationException("记忆不存在，请先 CreateLogMemory");
            if (module.IsCommitted)
                return ToolResult.Error(context.ToolCallId, "记忆已提交，工作记忆为静态文本，不能追加记忆锚点。");

            var svc = new MemoryFileService(module.MemoryRoot);

            // 3. 重复覆盖校验（QI12）：锚点列表查重 + 压缩投影查重 + 记录存在性
            var conv = context.Agent.Conversation;
            foreach (var rid in recordIds)
            {
                if (svc.HasCoveredRecord(memoryId, rid))
                    return ToolResult.Error(context.ToolCallId, $"recordId '{rid}' 已被记忆锚点覆盖，不能重复覆盖。");
                if (cm.FindByRecordId(rid) is not null)
                    return ToolResult.Error(context.ToolCallId, $"recordId '{rid}' 已有压缩投影，不能作为记忆锚点覆盖目标。");
                if (FindRecordById(conv, rid) is null)
                    return ToolResult.Error(context.ToolCallId, $"recordId '{rid}' 不存在或已被删除。");
            }

            // 4. 生成锚点 ID + 工作记忆追加锚点区块
            var anchorId = Guid.NewGuid().ToString("N");
            svc.AppendMemoryAnchor(memoryId, anchorId, summary ?? "", recordIds);

            return ToolResult.Success(context.ToolCallId,
                JsonSerializer.Serialize(new { memoryId, anchorId, coveredCount = recordIds.Count, status = "created" }, ToolResult.ResultJsonOptions));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>
    /// 删除记忆锚点。从工作记忆移除锚点区块（含摘要与覆盖记录元信息），解除其覆盖记录的待删除标记（可再次被覆盖）。
    /// </summary>
    [ToolFunction("删除记忆锚点。从工作记忆移除锚点区块（含摘要），解除其覆盖记录的待删除标记（这些记录可再次被覆盖）。")]
    public static ToolResult DeleteMemoryAnchor(
        [ToolParameter("记忆 Id")] string memoryId,
        [ToolParameter("记忆锚点 Id")] string anchorId,
        ToolCallContext context = null!)
    {
        try
        {
            var cm = GetCompressionModule(context.Agent);
            cm.RequireActiveContextMaintenanceContext();          // 1. 权限

            var module = FindMemoryModule(context.Agent, memoryId) // 2. 校验存在
                ?? throw new InvalidOperationException("记忆不存在，请先 CreateLogMemory");
            if (module.IsCommitted)
                return ToolResult.Error(context.ToolCallId, "记忆已提交，工作记忆为静态文本，不能删除记忆锚点。");

            // 3. 移除锚点区块（含摘要 + [覆盖记录] 元信息）
            var svc = new MemoryFileService(module.MemoryRoot);
            var removed = svc.RemoveMemoryAnchor(memoryId, anchorId);
            if (!removed)
                return ToolResult.Error(context.ToolCallId, $"记忆锚点 '{anchorId}' 不存在。");

            return ToolResult.Success(context.ToolCallId,
                JsonSerializer.Serialize(new { memoryId, anchorId, status = "deleted" }, ToolResult.ResultJsonOptions));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>
    /// 提交记忆。物理删除记忆锚点覆盖的对话历史 + 清除上下文管理者对话记录（含自己）+ 工作记忆静态化，
    /// 标记已提交（管理者和原 role 均可见）。返回后自然进入下一轮（role 不变）。
    /// </summary>
    [ToolFunction("提交记忆。物理删除记忆锚点覆盖的对话历史 + 清除上下文管理者对话记录 + 工作记忆静态化，标记已提交（管理者和原 role 均可见）。返回后自动进入下一轮。")]
    public static ToolResult CommitMemory(
        [ToolParameter("记忆 Id")] string memoryId,
        ToolCallContext context = null!)
    {
        try
        {
            var cm = GetCompressionModule(context.Agent);
            cm.RequireActiveContextMaintenanceContext();          // 1. 权限

            var module = FindMemoryModule(context.Agent, memoryId) // 2. 校验
                ?? throw new InvalidOperationException("记忆不存在，请先 CreateLogMemory");
            if (module.IsCommitted)
                return ToolResult.Error(context.ToolCallId, "记忆已提交，不能重复提交。");

            var svc = new MemoryFileService(module.MemoryRoot);

            // 3. 从记忆锚点列表解析 coveredRecordIds，逐条物理删除对话历史（QI14：复用 DirectDelete，RemoveRecord + 级联删投影）
            //    顺序：先删覆盖的对话历史（标记在锚点列表，RemoveEntriesByOwnerRoleId 不会删它们），再删管理者记录
            var anchors = svc.ReadMemoryAnchors(memoryId);
            foreach (var anchor in anchors)
            {
                foreach (var rid in anchor.CoveredRecordIds)
                    cm.DirectDelete(rid);
            }

            // 4. 工作记忆静态化（锚点列表 → 静态文本，剔除覆盖记录元信息）
            svc.StaticizeWorkMemory(memoryId);

            // 5. 清除上下文管理者记录（含自己所在 entry）
            context.Agent.Conversation?.RemoveEntriesByOwnerRoleId("ContextManagerRole");

            // 6. 标记提交（可见性转换：未提交→仅管理者可见，已提交→全部可见 + 自动注入）
            module.MarkCommitted();

            // 7. 返回
            return ToolResult.Success(context.ToolCallId,
                JsonSerializer.Serialize(new { memoryId, status = "committed", next = "auto" }, ToolResult.ResultJsonOptions));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    // ═══════════════════════════════════════════
    //  全局读工具
    // ═══════════════════════════════════════════

    /// <summary>列出记忆索引（index.md 窗口化：标题+一句话摘要）。</summary>
    [ToolFunction("列出记忆索引（标题 + memoryId）。业务 role 据索引调用 ReadMemory 读详情。")]
    public static ToolResult ListMemories(ToolCallContext context = null!)
    {
        try
        {
            var svc = MemoryFileService.FromWorkspace(context.Agent.Config?.WorkspaceRoot ?? "");
            var md = svc.ReadIndexMd();
            return ToolResult.Success(context.ToolCallId,
                JsonSerializer.Serialize(new { index = md }, ToolResult.ResultJsonOptions));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>读取记忆全文（日志记忆 + 工作记忆成对）。</summary>
    [ToolFunction("读取记忆全文（日志记忆 + 工作记忆成对返回）。")]
    public static ToolResult ReadMemory(
        [ToolParameter("记忆 Id")] string memoryId,
        ToolCallContext context = null!)
    {
        try
        {
            var svc = MemoryFileService.FromWorkspace(context.Agent.Config?.WorkspaceRoot ?? "");
            var log = svc.ReadLogMemory(memoryId);
            var work = svc.ReadWorkMemory(memoryId);
            if (log is null && work is null)
                return ToolResult.Error(context.ToolCallId, $"记忆 '{memoryId}' 不存在");

            var obj = new JsonObject
            {
                ["memoryId"] = memoryId,
                ["log"] = log is not null
                    ? new JsonObject
                    {
                        ["title"] = log.Title,
                        ["createdAt"] = log.CreatedAt,
                        ["requirement"] = log.Requirement,
                        ["implementation"] = log.Implementation,
                        ["process"] = log.Process,
                        ["result"] = log.Result,
                    }
                    : null,
                ["workMemory"] = work ?? null,
            };
            // 不转义非 ASCII（中文原文透传 agent 可读）
            return ToolResult.Success(context.ToolCallId,
                obj.ToJsonString(ToolResult.ResultJsonOptions));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    /// <summary>卸载记忆：从当前 agent 上下文窗口卸载（停用记忆模块），文件保留。</summary>
    [ToolFunction("卸载记忆：从当前 agent 上下文窗口卸载（停用记忆模块），记忆文件保留。")]
    public static ToolResult UnloadMemory(
        [ToolParameter("记忆 Id")] string memoryId,
        ToolCallContext context = null!)
    {
        try
        {
            var module = FindMemoryModule(context.Agent, memoryId)
                ?? throw new InvalidOperationException("记忆未加载");
            context.Agent.ContextManager!.UnregisterContributor(module);
            context.Agent.RemoveModule(module);
            return ToolResult.Success(context.ToolCallId,
                JsonSerializer.Serialize(new { memoryId, status = "unloaded" }, ToolResult.ResultJsonOptions));
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }
}
