using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 端到端流程测试——验证 Agent 核心流程能跑通。
/// 测试 1 使用真实 DeepSeek API；测试 2 直接在 DebugSystem 触发工具调用链路（绕过 LLM）。
/// 宽松断言（有条目、不崩溃），不验证具体回复内容。
/// </summary>
public class FlowSystemTests
{
    private static ToolFunction CreateEchoTool()
    {
        return new ToolFunctionFromDelegate(
            "test",
            "echo",
            "回显工具——原样返回输入消息",
            new List<ToolParameter>
            {
                new("msg", "要回显的消息", typeof(string)),
            },
            typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, $"\"{ctx.GetArgument<string>("msg")}\"")));
    }

    /// <summary>
    /// 测试 1：用户输入 → 流程执行 → 无工具调用 → 等待用户输入。
    /// 验证流程能跑通：UserInputEntry + ParseResultEntry 出现在对话历史中。
    /// 依赖真实 DeepSeek API，网络不可用时跳过。
    /// </summary>
    [Fact]
    public async Task 端到端_用户输入_无工具调用_流程跑通()
    {
        var agent = CreateAgentWithDeepSeek();
        var debug = agent.AgentFlow!.DebugSystem!;
        Assert.NotNull(debug);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));

        // 后台启动流程
        var runTask = Task.Run(() => debug.RunAsync(cts.Token), cts.Token);

        // 提交用户输入
        debug.SubmitUserInput("你好，请简单回复一句话");

        // 等待 UserInputEntry + ParseResultEntry（至少 2 条）
        // 真实 API 可能因网络/限流超时——捕获后跳过而非失败
        try
        {
            await debug.WaitForEntriesAsync(2, cts.Token);
        }
        catch (OperationCanceledException)
        {
            // 网络不可用或 API 限流，跳过断言
            cts.Cancel();
            try { await runTask; } catch (OperationCanceledException) { }
            return;
        }

        // 验证有条目
        var entries = debug.GetConversationSnapshot();
        Assert.True(entries.Count >= 2);

        // 第一条应为 UserInputEntry
        Assert.IsType<UserInputEntry>(entries[0]);

        // 至少有一条 ParseResultEntry
        Assert.Contains(entries, e => e is ParseResultEntry);

        // 取消停止
        cts.Cancel();
        try { await runTask; } catch (OperationCanceledException) { }
    }

    /// <summary>
    /// 测试 2：直接在 DebugSystem 触发工具调用链路（绕过 LLM）。
    /// 用构造的 AiResponse（含 tool_call）调用 TriggerToolCallsDirectly，
    /// 验证：ParseResultEntry 创建 → 工具执行 → ToolResultRecord 写入 → LayerCompleteSignal 投递到 Channel（ADR 0026）。
    /// 不启动 RunFlowSystem，仅测试工具执行链路本身。
    /// </summary>
    [Fact]
    public async Task 端到端_直接触发工具调用链路_工具执行并投递信号()
    {
        var toolRegistry = new ToolRegistryModule();
        toolRegistry.Register(CreateEchoTool());

        var agent = CreateAgentWithDeepSeek(toolRegistry);
        var debug = agent.AgentFlow!.DebugSystem!;
        Assert.NotNull(debug);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        // 构造含 tool_call 的 AiResponse（绕过 LLM）
        var toolCalls = new List<MessageToolCall>
        {
            new("tc-1", "echo", """{"msg":"hello"}""")
        };
        var fakeResponse = new AiResponse("我来调用工具", null, toolCalls, null);

        // 直接触发工具调用链路（不启动 RunFlowSystem）
        var parseResult = await debug.TriggerToolCallsDirectly(fakeResponse, cts.Token);

        // 验证 ParseResult 有工具调用
        Assert.True(parseResult.HasToolCalls);

        // 验证 ParseResultEntry 出现在对话历史
        var entries = debug.GetConversationSnapshot();
        Assert.Single(entries);
        var parseEntry = Assert.IsType<ParseResultEntry>(entries[0]);
        Assert.NotNull(parseEntry.AssistantRecord);

        // 等待 fire-and-forget 工具执行完成（通过轮询 ToolResultRecord 是否写入）
        IReadOnlyList<(ToolCallRecord Call, ToolResultRecord? Result)> toolRecords = parseEntry.GetToolRecords();
        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (toolRecords[0].Result == null && !waitCts.IsCancellationRequested)
        {
            await Task.Delay(50, waitCts.Token);
            toolRecords = parseEntry.GetToolRecords();
        }

        // 验证 ToolResultRecord 已写入（工具执行完成）
        Assert.NotNull(toolRecords[0].Result);
        Assert.Equal(ToolResultStatus.Success, toolRecords[0].Result!.Status);

        // 验证 ToMessages 含 1 助手 + 1 tool_call + 1 tool_result
        var messages = parseEntry.ToMessages();
        Assert.Equal(3, messages.Count);
        Assert.Contains("assistant", messages[0].Tags);
        Assert.Contains("tool_call", messages[1].Tags);
        Assert.Contains("tool_result", messages[2].Tags);

        // 验证 LayerCompleteSignal 被投递到 Channel（ADR 0026：阻塞 layer 全部完成投递一次）
        bool hasSignal = await agent.AgentFlow!.Reader.WaitToReadAsync(cts.Token);
        Assert.True(hasSignal);

        var signal = await agent.AgentFlow!.Reader.ReadAsync(cts.Token);
        var layerCompleteSignal = Assert.IsType<LayerCompleteSignal>(signal);
        Assert.NotNull(layerCompleteSignal.LayerId);
    }

    /// <summary>创建加载真实 DeepSeek API 配置的 Agent（封装 Obsolete 调用）。</summary>
    private static Agent CreateAgentWithDeepSeek(ToolRegistryModule? toolRegistry = null)
    {
#pragma warning disable CS0618
        return TestAgentFactory.CreateWithDeepSeek(toolRegistry);
#pragma warning restore CS0618
    }
}
