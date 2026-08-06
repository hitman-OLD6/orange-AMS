using System.Text.Json;

using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Tools;

namespace Orange.Ams.Systems;

/// <summary>
/// 回复解析机制--附着在 ConversationModule 上。
/// 解析 AiResponse -> 构造 ParseResultEntry + ToolCallHandle -> 触发 ToolExecutionSystem。
/// 返回 ParseResult 供 RunFlowSystem 控制权交换判定。
/// 简化模型：layer 参数不再注入，同一次回复的所有 tool_call 共享同一 auto layer。
/// </summary>
public sealed class ReplyParseSystem(ConversationModule host, Agent owner) : SystemBase(host, owner)
{
    /// <summary>解析 AiResponse -> 构造 ParseResultEntry + ToolCallHandle -> 触发 ToolExecutionSystem -> 返回 ParseResult。</summary>
    public Task<ParseResult> ParseAsync(AiResponse response, CancellationToken ct)
    {
        var parseEntry = new ParseResultEntry(Guid.NewGuid().ToString());
        var currentRoleId = Owner.Role?.RoleId ?? "";
        var now = DateTime.UtcNow;

        // 有文本内容或有工具调用时，都创建 AssistantRecord
        // （API 要求 tool 消息前必须有带 tool_calls 的 assistant 消息）
        if (!string.IsNullOrEmpty(response.Content) || response.ToolCalls is { Count: > 0 })
        {
            var assistantRecord = new AssistantRecord(
                $"{parseEntry.BuildId}#assistant",
                response.Content ?? "",
                now,
                response.ThinkingContent,
                currentRoleId);
            parseEntry.SetAssistantRecord(assistantRecord);
        }

        if (response.ToolCalls is { Count: > 0 })
        {
            string defaultLayer = Owner.ToolRegistry!.AllocateLayer();
            var layersToExecute = new HashSet<string>();

            foreach (var toolCall in response.ToolCalls)
            {
                // 解析参数，提取 layer（简化模型：layer 参数不再注入，保留提取逻辑剥离 LLM 幻觉的 layer 参数）
                var (layer, cleanArgs) = ExtractProtocolParams(toolCall.ArgumentsJson);

                // 工具 Schema 后置模式（ADR 0039）：从 wrapper arguments 中解包真实工具名和参数
                string functionName;
                string realArgs;
                if (Owner.Config!.UseToolCatalog)
                {
                    (functionName, realArgs) = UnwrapToolCall(cleanArgs);
                }
                else
                {
                    functionName = toolCall.FunctionName;
                    realArgs = cleanArgs;
                }

                // LLM 指定用指定的，否则用默认（简化模型下 layer 恒为 null，所有 tool_call 共享 defaultLayer）
                var actualLayer = layer ?? defaultLayer;

#if false
                // ==================================================================
                //  封存：async_exec 解析阶段处理（简化模型已移除）
                //  原逻辑：async_exec 工具在解析阶段内联处理，不创建 Handle，直接标记 layer 为异步。
                //  简化后：async_exec 工具已封存，同一次回复的所有 tool_call 共享同一 auto layer。
                // ==================================================================
                if (toolCall.FunctionName == "async_exec")
                {
                    // 解析 async_exec 的业务参数 layer（从 cleanArgs 取）
                    var targetLayer = ExtractAsyncExecLayer(cleanArgs);

                    // 调 AsyncExecTool.ApplyAsyncMark 内联标记 layerState.IsAsync
                    var asyncResult = AsyncExecTool.ApplyAsyncMark(targetLayer, Owner);

                    // 写 final ToolResultRecord（不写 pending，直接 final）
                    var asyncResultRecord = asyncResult.ProduceResultRecord(parseEntry.BuildId, now, currentRoleId);
                    parseEntry.RegisterToolCall(new ToolCallRecord(
                        $"{parseEntry.BuildId}#call-{toolCall.Id}",
                        toolCall.Id,
                        toolCall.FunctionName,
                        cleanArgs,
                        now,
                        currentRoleId));
                    parseEntry.SetToolResult(toolCall.Id, asyncResultRecord);
                    continue; // 继续下一个 tool_call
                }
#endif

                // 普通工具：构造 ToolCallRecord（决策 74：Id 规则，用清理/解包后的参数）
                var callRecord = new ToolCallRecord(
                    $"{parseEntry.BuildId}#call-{toolCall.Id}",
                    toolCall.Id,
                    functionName,
                    realArgs,
                    now,
                    currentRoleId);
                parseEntry.RegisterToolCall(callRecord);

                // ADR 0024：立即写入 pending ToolResultRecord（满足 OpenAI API tool_call->tool_result 配对）
                var pendingResult = ToolResult.Pending(toolCall.Id);
                var pendingRecord = pendingResult.ProduceResultRecord(parseEntry.BuildId, now, currentRoleId);
                parseEntry.SetToolResult(toolCall.Id, pendingRecord);

                // 解析超时：委托类工具不设工具级超时（由 CreateToolWaitCts 的后端配置超时 + 父级 CT 控制），
                // 普通工具读 Timeout ?? DefaultToolTimeout
                var function = Owner.ToolRegistry!.GetToolFromAnyProvider(functionName);
                var timeout = function is not null && function.UseDelegationTimeout
                    ? Timeout.InfiniteTimeSpan
                    : function?.Timeout ?? Owner.Config!.DefaultToolTimeout;

                // 构造 ToolCallHandle（简化模型：传 actualLayer 而非 layer，确保 context.LayerId 始终有效）
                var handle = new ToolCallHandle(
                    toolCall.Id,
                    functionName,
                    realArgs,
                    parseEntry,
                    ct,
                    timeout,
                    actualLayer);

                Owner.ToolRegistry!.RegisterToolCall(actualLayer, handle);
                layersToExecute.Add(actualLayer);
            }

            host.AddEntry(parseEntry);

            // 触发 ToolExecutionSystem（fire-and-forget，不 await，无 ct 参数）
            // 简化模型：所有 tool_call 共享同一 defaultLayer，只需执行一个 layer
            if (Owner.ToolRegistry!.ExecutionSystem != null)
            {
                foreach (var layerId in layersToExecute)
                {
                    Owner.ToolRegistry!.ExecutionSystem.ExecuteLayer(layerId, Owner);
                }
            }

            return Task.FromResult(new ParseResult(true, parseEntry));
        }
        else
        {
            host.AddEntry(parseEntry);
            return Task.FromResult(new ParseResult(false, parseEntry));
        }
    }

    /// <summary>从 ArgumentsJson 提取 layer 参数，返回清理后的参数 JSON（简化模型：layer 不再注入，保留剥离逻辑）。</summary>
    private static (string? layer, string cleanArgs) ExtractProtocolParams(string? argumentsJson)
    {
        string? layer = null;

        if (string.IsNullOrEmpty(argumentsJson))
            return (layer, "{}");

        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            var dict = new Dictionary<string, JsonElement>();
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                // layer 是协议参数，剥离后不传入工具（防御性：LLM 幻觉的 layer 参数也会被剥离）
                if (prop.Name == "layer" && prop.Value.ValueKind == JsonValueKind.String)
                    layer = prop.Value.GetString();
                else
                    dict[prop.Name] = prop.Value.Clone();
            }
            var cleanArgs = JsonSerializer.Serialize(dict);
            return (layer, cleanArgs);
        }
        catch (Exception ex)
        {
            // H1 修复：记录日志而非完全静默
            System.Diagnostics.Debug.WriteLine(
                $"[ReplyParseSystem] ExtractProtocolParams 解析失败: {ex.Message}, 原始: {argumentsJson}");
            return (layer, argumentsJson);
        }
    }

    /// <summary>从 wrapper tool 的参数中解包真实工具名和参数（ADR 0039 工具 Schema 后置模式）。</summary>
    /// <param name="wrapperArgsJson">wrapper tool 的参数 JSON，格式为 {toolid: string, arguments: object}。</param>
    /// <returns>(toolid, realArgs)。解析失败时返回 ("", "{}")，让"工具未注册"路径自然处理。</returns>
    private static (string toolid, string realArgs) UnwrapToolCall(string wrapperArgsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(wrapperArgsJson);
            var toolid = doc.RootElement.TryGetProperty("toolid", out var toolidEl)
                && toolidEl.ValueKind == JsonValueKind.String
                    ? toolidEl.GetString() ?? ""
                    : "";
            var realArgs = doc.RootElement.TryGetProperty("arguments", out var argsEl)
                && argsEl.ValueKind == JsonValueKind.Object
                    ? JsonSerializer.Serialize(argsEl)
                    : "{}";
            return (toolid, realArgs);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ReplyParseSystem] UnwrapToolCall 解析失败: {ex.Message}, 原始: {wrapperArgsJson}");
            return ("", "{}");
        }
    }

#if false
    // ==================================================================
    //  封存：ExtractAsyncExecLayer（简化模型已移除，async_exec 工具已封存）
    // ==================================================================
    /// <summary>
    /// 从 async_exec 的 cleanArgs 提取 layer 业务参数（ADR 0026）。
    /// async_exec 的 layer 是业务参数（不是协议参数），不经 ExtractProtocolParams 剥离--由方法签名接收。
    /// 此处从清理后的参数 JSON 中读 layer 字段。
    /// </summary>
    private static string ExtractAsyncExecLayer(string cleanArgs)
    {
        try
        {
            using var doc = JsonDocument.Parse(cleanArgs);
            if (doc.RootElement.TryGetProperty("layer", out var layerEl) && layerEl.ValueKind == JsonValueKind.String)
                return layerEl.GetString() ?? "";
        }
        catch (Exception ex)
        {
            // H1 修复：记录日志而非完全静默
            System.Diagnostics.Debug.WriteLine(
                $"[ReplyParseSystem] ExtractAsyncExecLayer 解析失败: {ex.Message}");
        }
        return "";
    }
#endif
}
