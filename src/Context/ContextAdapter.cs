namespace Orange.Ams;

using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Tools;

/// <summary>
/// 上下文转接器——静态工具类，把 ContextContainer 转接为 AiRequest。
/// </summary>
public static class ContextAdapter
{
    /// <summary>把上下文容器转接为 AiRequest（含协议折叠，无模态内容）。</summary>
    public static AiRequest ToAiRequest(Agent agent, ContextContainer container)
        => ToAiRequest(agent, container, null);

    /// <summary>
    /// 把上下文容器转接为 AiRequest（含协议折叠 + 模态注册表构建）。
    /// 占位 message 保留在 messages 中（phase 1 注入时携带 GUID 标签），
    /// 模态数据按模态接口类型分组放入 ModalityRegistries。
    /// </summary>
    public static AiRequest ToAiRequest(
        Agent agent, ContextContainer container,
        IReadOnlyList<ExtendedModalityEntry>? extendedEntries)
    {
        var messages = FoldMessages(container.ToMessages());

        // 工具 Schema 后置模式（ADR 0039）
        IReadOnlyList<ToolFunction>? tools;
        if (agent.Config!.UseToolCatalog)
        {
            // 后置模式：tools 数组只含包装工具，真实 schema 以 catalog 消息注入
            var catalogProvider = agent.ToolRegistry?.RegistrySystem as IToolCatalogProvider;
            var catalog = catalogProvider?.BuildCatalog() ?? string.Empty;
            if (!string.IsNullOrEmpty(catalog))
            {
                // 有可见工具：tools = [wrapper]，catalog 消息追加到 messages 末尾
                tools = new[] { WrapperToolFunction.Instance };

                var catalogMsg = new Message(
                    Guid.NewGuid().ToString("N"),
                    AuthorRole.User,
                    new[] { new Fragment(Guid.NewGuid().ToString("N"), catalog) });
                catalogMsg.Tags.Add("tool-catalog");

                var messagesWithCatalog = new List<Message>(messages) { catalogMsg };
                messages = messagesWithCatalog;
            }
            else
            {
                // 无可见工具：tools = null，不追加 catalog
                tools = null;
            }
        }
        else
        {
            // 旧路径：tools 数组直接传真实 schema
            tools = agent.ToolRegistry!.RegistrySystem?.GetVisibleTools();
            if (tools is { Count: 0 })
                tools = null;
        }

        // 从 AiServiceModule 取 RequestOptions
        var options = agent.AiService!.RequestOptions;

        // 无模态内容 -> ModalityRegistries = null
        if (extendedEntries is null || extendedEntries.Count == 0)
            return new AiRequest(messages, options, tools);

        // 构建模态注册表：按模态接口类型分组
        var registry = new Dictionary<Type, List<ContainerEntry>>();
        foreach (var entry in extendedEntries)
        {
            if (!registry.TryGetValue(entry.ModalityInterfaceType, out var list))
            {
                list = new List<ContainerEntry>();
                registry[entry.ModalityInterfaceType] = list;
            }
            list.Add(entry);
        }

        var modalityRegistries = registry
            .ToDictionary(kv => kv.Key, kv => (IReadOnlyList<ContainerEntry>)kv.Value.AsReadOnly());

        return new AiRequest(messages, options, tools, modalityRegistries);
    }

    /// <summary>协议折叠：把 1+2N 消息转为 OpenAI 兼容格式。</summary>
    /// <remarks>
    /// call 消息（标签 tool_call）折叠进最近的 assistant 消息的 ToolCalls 字段，call 消息本身不输出。
    /// result 消息（标签 tool_result）保留，设置 ToolCallId 字段。
    /// </remarks>
    private static IReadOnlyList<Message> FoldMessages(IReadOnlyList<Message> rawMessages)
    {
        var result = new List<Message>();
        Message? currentAssistant = null;
        // 诊断：收集所有已输出的 tool_call_id，检测 tool_result 是否有匹配
        var emittedToolCallIds = new HashSet<string>();

        foreach (var msg in rawMessages)
        {
            if (msg.Tags.Contains(ToolTags.ToolCall))
            {
                // call 消息：折叠进 assistant 消息的 ToolCalls
                if (currentAssistant != null && msg.ToolCalls != null)
                {
                    // 合并 ToolCalls 到 assistant 消息
                    // （Message 是 sealed 不可变，需创建新 Message）
                    var allToolCalls = (currentAssistant.ToolCalls ?? Array.Empty<MessageToolCall>())
                        .Concat(msg.ToolCalls)
                        .ToList();
                    var newMsg = new Message(
                        currentAssistant.Id,
                        currentAssistant.Author,
                        currentAssistant.Fragments,
                        allToolCalls,
                        null);
                    // 从旧 assistant 复制标签到新消息
                    foreach (var tag in currentAssistant.Tags)
                        newMsg.Tags.Add(tag);
                    // 复制 ReasoningContent（thinking 模式 tool call 轮次需传回 API）
                    newMsg.ReasoningContent = currentAssistant.ReasoningContent;
                    currentAssistant = newMsg;
                }
                else if (currentAssistant == null && msg.ToolCalls is { Count: > 0 })
                {
                    // H7 修复：孤立 tool_call（无前置 assistant 消息）不应静默丢弃
                    // 创建合成 assistant 消息承载 tool_calls，避免 API 收到孤立 tool_result 导致 400
                    currentAssistant = new Message(
                        msg.Id,
                        AuthorRole.Assistant,
                        new[] { new Fragment(Guid.NewGuid().ToString("N"), "") },
                        msg.ToolCalls.ToList(),
                        null);
                    currentAssistant.Tags.Add(ToolTags.Assistant);
                }
                // call 消息本身不输出
            }
            else if (msg.Tags.Contains(ToolTags.Assistant))
            {
                // assistant 消息：作为当前折叠目标
                FlushAssistant();
                currentAssistant = msg;
            }
            else
            {
                // 其他消息（user/system/tool_result）：先输出待折叠的 assistant
                FlushAssistant();
                // 诊断：检测 tool_result 无匹配 tool_call
                if (msg.Tags.Contains(ToolTags.ToolResult) && msg.ToolCallId is { } resultId)
                {
                    if (!emittedToolCallIds.Contains(resultId))
                    {
                        Console.Error.WriteLine(
                            $"[FoldMessages] WARNING: tool_result '{resultId}' 无匹配 tool_call！消息数={rawMessages.Count} 已输出tool_call数={emittedToolCallIds.Count}");
                    }
                }
                result.Add(msg);
            }
        }

        FlushAssistant();

        return result;

        void FlushAssistant()
        {
            if (currentAssistant == null)
                return;
            // 防御：API 要求 assistant 消息必须设置 content 或 tool_calls
            // 若两者皆空（如 LLM 回复空内容且无工具调用），跳过该消息避免 400 错误
            if (!HasContentOrToolCalls(currentAssistant))
            {
                currentAssistant = null;
                return;
            }
            // 诊断：记录已输出的 tool_call_id
            if (currentAssistant.ToolCalls is { } calls)
            {
                foreach (var tc in calls)
                    emittedToolCallIds.Add(tc.Id);
            }
            result.Add(currentAssistant);
            currentAssistant = null;
        }
    }

    /// <summary>检查 assistant 消息是否有有效的 content 或 ToolCalls。</summary>
    private static bool HasContentOrToolCalls(Message msg)
    {
        // 有 ToolCalls → 合法
        if (msg.ToolCalls is { Count: > 0 })
            return true;
        // 有非空内容 → 合法
        var content = string.Join("", msg.Fragments.Select(f => f.Content));
        return !string.IsNullOrEmpty(content);
    }
}
