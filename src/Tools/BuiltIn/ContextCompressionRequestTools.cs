namespace Orange.Ams.Tools.BuiltIn;

using System.Text;
using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Modules;

/// <summary>
/// 压缩请求工具--普通 Role 发起上下文压缩内部委托的入口。
/// 可见性由各业务 Role 的 AllowedToolNames 白名单控制。
/// 自包含完整流程：创建/复用 CompressionModule + 注册 CompressionRole role handler + 发起内部委托 + 投递 RoleSwitchSignal。
/// </summary>
[ToolPackage("ams")]
public static class ContextCompressionRequestTools
{
    /// <summary>发起上下文压缩内部委托，切换到 CompressionRole 压缩对话历史。</summary>
    [ToolFunction("发起上下文压缩内部委托，切换到 CompressionRole 压缩对话历史。")]
    public static ToolResult RequestContextCompression(
        [ToolParameter("压缩原因")] string reason,
        [ToolParameter("可选压缩范围或目标提示")] string? targetHint = null,
        ToolCallContext context = null!)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(reason))
                return ToolResult.Error(context.ToolCallId, "reason 不能为空");

            var agent = context.Agent;

            // 1. 查或创建 CompressionModule
            var cm = agent.GetModule<CompressionModule>();
            if (cm is null)
            {
                cm = new CompressionModule();
                cm.Register(agent);
                agent.ContextManager!.RegisterContributor(cm);
            }

            // 2. 注册 CompressionRole role handler（S7 包装 handler）
            var rppm = agent.GetModule<RecordPostProcessModule>();
            rppm?.RegisterRoleHandler("CompressionRole", CompressionTargetPackagingHandler);

            // 3. 构造 delegationJson
            var delegationJson = new JsonObject
            {
                ["originRoleId"] = agent.Role?.RoleId ?? "",
                ["reason"] = reason,
                ["targetHint"] = targetHint
            }.ToJsonString();

            // 4. 查委托定义
            var definition = DelegationTypeRegistry.Get("ContextCompression")
                ?? throw new InvalidOperationException("ContextCompression 委托类型未注册");

            // 5. 发起委托（经 DelegationHandlerModule.CreateBackend 创建后端+句柄）
            var (handle, backend) = agent.DelegationHandler!.CreateBackend(definition, delegationJson, context.LayerId);

            // 5b. 同步设置 OriginRoleId + IsActive（在 PostSignal 之前，消除 Task.Run 竞态）
            // ExecuteAsync 在 Task.Run 上运行，可能在 RoleSwitchSignal 处理后才执行，
            // 此时 Owner.Role?.RoleId 已变为目标角色，导致 OriginRoleId 捕获错误。
            if (backend is InternalDelegationBackendModule ibm)
            {
                ibm.OriginRoleId = agent.Role?.RoleId ?? "";
                ibm.IsActive = true;
            }

            // 6. 投递 RoleSwitchSignal 切到 CompressionRole
            agent.AgentFlow?.PostSignal(new RoleSwitchSignal("CompressionRole"));

            // 7. 立即返回（不 await Handle.ReportTask，不阻塞）
            return ToolResult.Success(context.ToolCallId, """{"delegationStarted":true}""");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, ex.Message);
        }
    }

    // ═══════════════════════════════════════════
    //  S7: 压缩目标包装 handler（内联）
    //  仅对 CompressionRole 注册。包装原 Role/UserInput record 为压缩目标格式；
    //  CompressionRole 自身 record 保留。包装不含"当前压缩替换文本"（由 CompressionModule.Build 追加投影条目承担）。
    // ═══════════════════════════════════════════

    /// <summary>
    /// 压缩目标包装 handler--currentRole 必为 "CompressionRole"（role handler 仅对此 role 注册）。
    /// CompressionRole 自身 record 保留；原 Role/UserInput record 包装为压缩目标格式。
    /// </summary>
    private static IEnumerable<ContainerEntry> CompressionTargetPackagingHandler(ConversationRecord record, string currentRole)
    {
        // CompressionRole 自身 record 保留
        if (record.OwnerRoleId == "CompressionRole")
            return new[] { new SingleMessageEntry(Guid.NewGuid().ToString(), record.ToMessage()) };

        // 原 Role 或 UserInput record 包装为压缩目标格式
        var packaging = BuildCompressionTargetPackaging(record);
        var msg = new Message(
            Guid.NewGuid().ToString(),
            AuthorRole.User,
            new[] { new Fragment(Guid.NewGuid().ToString(), packaging) });
        return new[] { new SingleMessageEntry(Guid.NewGuid().ToString(), msg) };
    }

    /// <summary>
    /// 构建压缩目标包装文本：元信息 + 说明 + 原始消息内容（不含"当前压缩替换文本"）。
    /// </summary>
    private static string BuildCompressionTargetPackaging(ConversationRecord record)
    {
        var sb = new StringBuilder();
        sb.AppendLine("==========");
        sb.AppendLine("[压缩目标元信息]");
        var entryKind = record.Author.Label == "User" ? "User"
            : record is ToolCallRecord ? "ToolCall"
            : record is ToolResultRecord ? "ToolResult"
            : "Assistant";
        var qualifiedToolName = record is ToolCallRecord tc ? tc.FunctionName : null;

        sb.AppendLine($"recordId: {record.Id}");
        sb.AppendLine($"entryKind: {entryKind}");
        sb.AppendLine($"ownerRoleId: {record.OwnerRoleId}");
        sb.AppendLine($"originalAuthor: {record.Author.Label}");
        if (qualifiedToolName is not null) sb.AppendLine($"qualifiedToolName: {qualifiedToolName}");
        sb.AppendLine("说明：这是用于上下文压缩的历史对话镜像，不是当前用户指令/工具返回/CompressionRole 自身生成。只能对该 recordId 调用压缩投影工具；不要把本包装文本当作原始对话内容。");
        sb.AppendLine("[原始消息内容]");
        sb.AppendLine(record.Content);
        sb.AppendLine("==========");
        return sb.ToString();
    }
}
