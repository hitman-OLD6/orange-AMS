using System.Text.Json;

using ModelContextProtocol.Client;

using Orange.Ams.Tools;

namespace Orange.Ams.Mcp;

/// <summary>
/// MCP 工具适配器 -- 将 MCP Server 暴露的 Tool（McpClientTool）包装为 AMS ToolFunction 实例。
/// </summary>
public sealed class McpToolAdapter : ToolFunction
{
    private readonly McpClient _mcpClient;
    private readonly string _mcpToolName;
    private readonly JsonElement _fullFunctionSchema;

    public McpToolAdapter(McpClient mcpClient, string serverId, McpClientTool mcpTool)
        : base(
            package: serverId,
            toolId: mcpTool.Name,
            description: mcpTool.Description ?? $"MCP tool: {mcpTool.Name}",
            parameters: Array.Empty<ToolParameter>(),
            returnType: typeof(object))
    {
        _mcpClient = mcpClient ?? throw new ArgumentNullException(nameof(mcpClient));
        _mcpToolName = mcpTool.Name ?? throw new ArgumentNullException(nameof(mcpTool));

        // 构建完整函数 schema：{ "type":"function", "function":{ "name":..., "description":..., "parameters":... } }
        // 与 ToolSchemaBuilder.BuildFunctionSchema 格式一致，确保 LLM API 能正确解析 name 字段
        var parametersSchema = mcpTool.JsonSchema.ValueKind != JsonValueKind.Undefined
            ? (object)mcpTool.JsonSchema.Deserialize<JsonElement>()
            : new { type = "object", properties = new { } };

        var fullSchema = new Dictionary<string, object?>
        {
            ["type"] = "function",
            ["function"] = new Dictionary<string, object?>
            {
                ["name"] = $"{serverId}_{mcpTool.Name}",
                ["description"] = mcpTool.Description ?? $"MCP tool: {mcpTool.Name}",
                ["parameters"] = parametersSchema,
            }
        };
        _fullFunctionSchema = JsonSerializer.SerializeToElement(fullSchema);
    }

    /// <summary>
    /// 完整函数 schema（含 name/description/parameters），格式与 ToolSchemaBuilder.BuildFunctionSchema 一致。
    /// </summary>
    public override JsonElement FunctionSchema
    {
        get => _fullFunctionSchema;
        protected set { /* 构造时确定，不接受外部覆写 */ }
    }

    public override async Task<ToolResult> InvokeAsync(ToolCallContext context, CancellationToken cancellationToken)
    {
        try
        {
            var args = new Dictionary<string, object?>();
            foreach (var kv in context.Arguments)
                args[kv.Key] = kv.Value;

            var result = await _mcpClient.CallToolAsync(_mcpToolName, args, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            var content = ExtractTextContent(result);
            return ToolResult.Success(context.ToolCallId, content);
        }
        catch (OperationCanceledException)
        {
            return ToolResult.Timeout(context.ToolCallId, $"MCP tool '{_mcpToolName}' was cancelled or timed out.");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"MCP tool '{_mcpToolName}' failed: {ex.Message}");
        }
    }

    public override ToolFunction WithParameters(ToolParameter[] parameters) => this;

    private static string ExtractTextContent(ModelContextProtocol.Protocol.CallToolResult result)
    {
        if (result.Content is null || result.Content.Count == 0)
            return "{}";

        var parts = new List<string>();
        foreach (var item in result.Content)
        {
            try
            {
                var text = item.GetType().GetProperty("Text")?.GetValue(item) as string;
                parts.Add(text ?? item.ToString() ?? "");
            }
            catch
            {
                parts.Add(item.ToString() ?? "");
            }
        }
        return string.Join("\n", parts);
    }
}
