using System.Text.Json;
using System.Text.Json.Nodes;
using Orange.Ams.Mcp;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// UI 测试员工具集 -- 窗口聚焦 + 实时截图 + 归一化坐标操作。
/// 工作流：ListWindows -> FocusWindow（启动实时截图循环）-> ExecuteActions/TakeScreenshot -> ReleaseFocus。
/// 坐标使用 0-1000 归一化坐标，工具内部换算到屏幕像素。
/// </summary>
[ToolPackage("uitest")]
public static class UITesterTools
{
    /// <summary>
    /// 列出所有可见顶层窗口。
    /// </summary>
    [ToolFunction("列出当前所有可见顶层窗口，返回窗口句柄 ID、标题、进程名。用于选择 FocusWindow 的目标。")]
    public static async Task<object> ListWindows(
        ToolCallContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var mcpClient = GetScreenOpsClient(context.Agent);
            if (mcpClient is null)
                return ToolResult.Error(context.ToolCallId, "screen-ops MCP Server 未连接。请确保通过 UITester 委托发起。");

            var result = await mcpClient.CallToolAsync("list_windows", null, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            var text = ExtractText(result);
            return new { success = true, windows = text };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"列出窗口失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 聚焦（前置）指定窗口并启动实时截图循环。
    /// </summary>
    [ToolFunction("聚焦指定窗口（选择目标窗口，不强制前置），并启动实时截图循环（每0.5秒截窗口客户区）。聚焦后才能执行 ExecuteActions/TakeScreenshot。windowId 来自 ListWindows。截图和操作不需要窗口在前台。")]
    public static async Task<object> FocusWindow(
        [ToolParameter("窗口句柄 ID（来自 ListWindows 的 windowId）")] long windowId,
        ToolCallContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var mcpClient = GetScreenOpsClient(context.Agent);
            if (mcpClient is null)
                return ToolResult.Error(context.ToolCallId, "screen-ops MCP Server 未连接。请确保通过 UITester 委托发起。");

            // 调用 MCP focus_window（SetForegroundWindow）
            var args = new Dictionary<string, object?> { ["windowId"] = windowId };
            var result = await mcpClient.CallToolAsync("focus_window", args, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            var text = ExtractText(result);
            if (text.Contains("\"success\":false"))
                return ToolResult.Error(context.ToolCallId, $"聚焦窗口失败: {text}");

            // 获取或创建 WindowFocusModule，启动截图循环
            var module = GetOrCreateWindowFocusModule(context.Agent);
            module.StartFocus(windowId, mcpClient);
            module.LatestToolEntryBuildId = context.ParseEntryBuildId;

            return new
            {
                success = true,
                windowId,
                message = "窗口已聚焦，实时截图循环已启动"
            };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"聚焦窗口失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 释放窗口聚焦，停止实时截图循环。
    /// </summary>
    [ToolFunction("释放窗口聚焦，停止实时截图循环。切换窗口时可直接调用 FocusWindow 自动替换，无需先 ReleaseFocus。")]
    public static object ReleaseFocus(
        ToolCallContext context)
    {
        try
        {
            var module = context.Agent.GetModule<WindowFocusModule>();
            if (module is null || !module.IsFocused)
                return new { success = true, message = "当前未聚焦窗口" };

            module.StopFocus();
            return new { success = true, message = "窗口聚焦已释放，截图循环已停止" };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"释放聚焦失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 批量执行操作序列。坐标使用 0-1000 归一化坐标。
    /// 整个批次取一次帧（开始前1张 + 结束后2张）。
    /// </summary>
    [ToolFunction("批量执行屏幕操作序列。接收操作 JSON 数组，坐标使用 0-1000 归一化坐标（0,0=窗口左上角，1000,1000=窗口右下角）。整个批次开始前取1张截图，结束后取2张截图。必须先调用 FocusWindow。操作类型: click/double_click/drag/long_press/scroll/type_text/key_press/wait。", TimeoutSeconds = 300)]
    public static async Task<object> ExecuteActions(
        [ToolParameter("操作 JSON 数组，坐标为 0-1000 归一化值，如 [{\"type\":\"click\",\"x\":500,\"y\":300},{\"type\":\"wait\",\"ms\":500}]")] string actions,
        ToolCallContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // 1. 检查窗口聚焦
            var module = context.Agent.GetModule<WindowFocusModule>();
            if (module is null || !module.IsFocused)
                return ToolResult.Error(context.ToolCallId, "未聚焦窗口。请先调用 FocusWindow 聚焦目标窗口。");

            // 2. 解析操作数组
            List<Dictionary<string, object?>> actionList;
            try
            {
                var arr = JsonNode.Parse(actions);
                if (arr is not JsonArray jsonArray)
                    return ToolResult.Error(context.ToolCallId, "操作 JSON 不是数组");

                actionList = [];
                foreach (var item in jsonArray)
                {
                    if (item is not JsonObject obj)
                        continue;
                    var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in obj)
                    {
                        dict[kv.Key] = JsonNodeToObject(kv.Value);
                    }
                    actionList.Add(dict);
                }
            }
            catch (Exception ex)
            {
                return ToolResult.Error(context.ToolCallId, $"操作 JSON 解析失败: {ex.Message}");
            }

            if (actionList.Count == 0)
                return ToolResult.Error(context.ToolCallId, "操作数组为空");

            var mcpClient = module.McpClient!;
            var stepsExecuted = 0;
            var errors = new List<string>();
            var operationTime = DateTime.Now;

            // 3. 取操作前帧
            var beforeFrame = module.GetFrameBefore(operationTime) ?? module.GetLatestFrame();

            // 4. 依次执行每个操作
            for (var i = 0; i < actionList.Count; i++)
            {
                var action = actionList[i];
                var actionType = action.TryGetValue("type", out var typeVal) ? typeVal?.ToString() ?? "" : "";

                if (string.IsNullOrEmpty(actionType))
                {
                    errors.Add($"操作 {i + 1}: 缺少 type 字段");
                    continue;
                }

                // wait 操作：纯等待，不调 MCP
                if (actionType == "wait")
                {
                    var ms = action.TryGetValue("ms", out var msVal) ? (int)ToDouble(msVal) : 1000;
                    await Task.Delay(ms, cancellationToken);
                }
                else
                {
                    // 查询窗口客户区尺寸
                    var rectArgs = new Dictionary<string, object?> { ["windowId"] = module.FocusedHwnd };
                    var rectResult = await mcpClient.CallToolAsync("query_client_rect", rectArgs, cancellationToken: cancellationToken)
                        .ConfigureAwait(false);
                    var rectText = ExtractText(rectResult);

                    // 解析客户区尺寸
                    var (clientW, clientH) = ParseClientRect(rectText);
                    if (clientW <= 0 || clientH <= 0)
                    {
                        errors.Add($"操作 {i + 1}: 无法获取窗口客户区尺寸");
                        continue;
                    }

                    // 归一化坐标换算到客户区相对像素坐标
                    var convertedAction = ConvertNormalizedToClient(action, clientW, clientH);

                    // 操作类型映射到窗口级 MCP 工具
                    var mcpToolName = MapActionToWindowTool(actionType);
                    if (mcpToolName is null)
                    {
                        errors.Add($"操作 {i + 1}: 不支持的操作类型 '{actionType}'");
                        continue;
                    }

                    // 注入 windowId 参数
                    convertedAction["windowId"] = module.FocusedHwnd;

                    // 调用 MCP 窗口级操作
                    var mcpResult = await CallMcpToolAsync(mcpClient, mcpToolName, convertedAction, cancellationToken);
                    if (!mcpResult.success)
                    {
                        errors.Add($"操作 {i + 1} ({actionType}): {mcpResult.error}");
                    }
                }

                stepsExecuted++;

                // 操作间短暂延迟，让 UI 有时间响应
                await Task.Delay(100, cancellationToken);
            }

            // 5. 等待 1 秒确保实时截图循环产生操作后帧，再取 2 帧
            await Task.Delay(1000, cancellationToken);
            var endTime = DateTime.Now;
            var afterFrames = module.GetFramesAfter(operationTime, 2, timeoutMs: 1000);

            // 6. 记录操作帧
            var summary = $"ExecuteActions({actionList.Count}步)";
            module.RecordOperation(operationTime, summary, beforeFrame, afterFrames);
            module.LatestToolEntryBuildId = context.ParseEntryBuildId;

            // 7. 返回结果
            var frameInfos = BuildFrameMetadata(beforeFrame, afterFrames, operationTime);

            return new
            {
                success = errors.Count == 0,
                stepsExecuted,
                totalActions = actionList.Count,
                frames = frameInfos,
                errors = errors.Count > 0 ? errors : null
            };
        }
        catch (OperationCanceledException)
        {
            return ToolResult.Timeout(context.ToolCallId, "批量操作执行超时或被取消。");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"批量操作执行失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 截图 -- 不执行任何操作，仅取当前帧（前1+后2）注入上下文。
    /// </summary>
    [ToolFunction("截取当前屏幕状态（前1张+后2张帧）。不执行任何输入操作。必须先调用 FocusWindow。可选传入标记文本描述截图用途。")]
    public static async Task<object> TakeScreenshot(
        [ToolParameter("截图标记文本（可选，如 '检查登录页面加载状态'）")] string? label = null,
        ToolCallContext context = null!,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var module = context.Agent.GetModule<WindowFocusModule>();
            if (module is null || !module.IsFocused)
                return ToolResult.Error(context.ToolCallId, "未聚焦窗口。请先调用 FocusWindow 聚焦目标窗口。");

            var operationTime = DateTime.Now;
            var beforeFrame = module.GetFrameBefore(operationTime) ?? module.GetLatestFrame();

            // 等待 1 秒确保实时截图循环产生操作后帧，再取 2 帧
            await Task.Delay(1000, cancellationToken);
            var afterFrames = module.GetFramesAfter(operationTime, 2, timeoutMs: 1000);

            var labelText = string.IsNullOrEmpty(label) ? "截图" : label;
            module.RecordOperation(operationTime, labelText, beforeFrame, afterFrames);
            module.LatestToolEntryBuildId = context.ParseEntryBuildId;

            var frameInfos = BuildFrameMetadata(beforeFrame, afterFrames, operationTime);

            return new
            {
                success = true,
                message = "截图已注入对话记录",
                frames = frameInfos
            };
        }
        catch (OperationCanceledException)
        {
            return ToolResult.Timeout(context.ToolCallId, "截图超时或被取消。");
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"截图失败: {ex.Message}");
        }
    }

    // ═══════════════════════════════════════════
    //  内部方法
    // ═══════════════════════════════════════════

    /// <summary>获取 screen-ops MCP Server 的 McpClient。</summary>
    private static ModelContextProtocol.Client.McpClient? GetScreenOpsClient(Agent agent)
    {
        var connModule = agent.GetModule<McpConnectionModule>();
        if (connModule is null) return null;

        var connection = connModule.Connections.FirstOrDefault(c => c.ServerId == "screen-ops");
        return connection?.Client;
    }

    /// <summary>获取或创建 WindowFocusModule 并注册到 Agent。</summary>
    private static WindowFocusModule GetOrCreateWindowFocusModule(Agent agent)
    {
        var module = agent.GetModule<WindowFocusModule>();
        if (module is not null)
            return module;

        module = new WindowFocusModule();
        module.Register(agent);
        agent.ContextManager!.RegisterContributor(module);
        agent.ContextManager.RegisterExtendedModalityContributor(module);
        return module;
    }

    /// <summary>调用 MCP 原子操作。</summary>
    private static async Task<(bool success, string? error)> CallMcpToolAsync(
        ModelContextProtocol.Client.McpClient mcpClient,
        string toolName,
        Dictionary<string, object?> action,
        CancellationToken ct)
    {
        try
        {
            // 构建参数字典（排除 type 字段）
            var args = new Dictionary<string, object?>();
            foreach (var kv in action)
            {
                if (kv.Key.Equals("type", StringComparison.OrdinalIgnoreCase))
                    continue;
                args[kv.Key] = kv.Value;
            }

            var result = await mcpClient.CallToolAsync(toolName, args, cancellationToken: ct)
                .ConfigureAwait(false);

            var text = ExtractText(result);
            if (text.Contains("\"success\":false"))
                return (false, text);

            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>归一化坐标 (0-1000) 换算到客户区相对像素坐标。</summary>
    private static Dictionary<string, object?> ConvertNormalizedToClient(
        Dictionary<string, object?> action, int clientW, int clientH)
    {
        var result = new Dictionary<string, object?>(action, StringComparer.OrdinalIgnoreCase);

        // 单坐标字段
        ConvertClientCoord(result, "x", "y", clientW, clientH);
        // 拖拽坐标
        ConvertClientCoord(result, "fromX", "fromY", clientW, clientH);
        ConvertClientCoord(result, "toX", "toY", clientW, clientH);

        return result;
    }

    /// <summary>换算一对坐标字段到客户区像素。</summary>
    private static void ConvertClientCoord(
        Dictionary<string, object?> action, string xKey, string yKey,
        int clientW, int clientH)
    {
        if (action.TryGetValue(xKey, out var xVal) && action.TryGetValue(yKey, out var yVal))
        {
            var nx = ToDouble(xVal);
            var ny = ToDouble(yVal);
            action[xKey] = (int)(nx / 1000.0 * clientW);
            action[yKey] = (int)(ny / 1000.0 * clientH);
        }
    }

    /// <summary>将各种数值类型（含 JsonElement）转为 double。</summary>
    private static double ToDouble(object? val)
    {
        return val switch
        {
            null => 0,
            IConvertible c => c.ToDouble(System.Globalization.CultureInfo.InvariantCulture),
            System.Text.Json.JsonElement el => el.ValueKind switch
            {
                System.Text.Json.JsonValueKind.Number => el.GetDouble(),
                _ => double.TryParse(el.GetString(), out var d) ? d : 0
            },
            _ => double.TryParse(val.ToString(), out var v) ? v : 0
        };
    }

    /// <summary>操作类型 -> 窗口级 MCP 工具名映射。</summary>
    private static string? MapActionToWindowTool(string actionType) => actionType switch
    {
        "click" => "window_click",
        "double_click" => "window_double_click",
        "drag" => "window_drag",
        "long_press" => "window_long_press",
        "scroll" => "window_scroll",
        "type_text" => "window_type_text",
        "key_press" => "window_key_press",
        _ => null
    };

    /// <summary>解析 query_client_rect 返回的 JSON，提取 (width, height)。</summary>
    private static (int w, int h) ParseClientRect(string json)
    {
        try
        {
            var obj = JsonNode.Parse(json);
            var w = obj?["width"]?.GetValue<int>() ?? 0;
            var h = obj?["height"]?.GetValue<int>() ?? 0;
            return (w, h);
        }
        catch
        {
            return (0, 0);
        }
    }

    /// <summary>构建帧元数据列表。</summary>
    private static List<object> BuildFrameMetadata(byte[]? beforeFrame, List<byte[]> afterFrames, DateTime operationTime)
    {
        var frames = new List<object>();

        if (beforeFrame is not null)
        {
            frames.Add(new { role = "before", timestamp = operationTime.ToString("o"), sizeBytes = beforeFrame.Length });
        }

        for (var i = 0; i < afterFrames.Count; i++)
        {
            frames.Add(new
            {
                role = "after",
                index = i + 1,
                timestamp = operationTime.AddMilliseconds(500 * (i + 1)).ToString("o"),
                sizeBytes = afterFrames[i].Length
            });
        }

        return frames;
    }

    /// <summary>从 CallToolResult 中提取文本内容。</summary>
    private static string ExtractText(ModelContextProtocol.Protocol.CallToolResult result)
    {
        if (result.Content is null || result.Content.Count == 0)
            return "";

        var parts = new List<string>();
        foreach (var item in result.Content)
        {
            var text = item.GetType().GetProperty("Text")?.GetValue(item) as string;
            parts.Add(text ?? item.ToString() ?? "");
        }
        return string.Join("\n", parts);
    }

    /// <summary>递归将 JsonNode 转换为 .NET 原生对象。</summary>
    private static object? JsonNodeToObject(JsonNode? node)
    {
        if (node is null) return null;
        return node switch
        {
            JsonValue val when val.TryGetValue<object>(out var v) => v,
            JsonValue val => val.ToString(),
            JsonArray arr => arr.Select(JsonNodeToObject).ToList(),
            JsonObject obj => obj.ToDictionary(kv => kv.Key, kv => JsonNodeToObject(kv.Value)),
            _ => node.ToString()
        };
    }
}
