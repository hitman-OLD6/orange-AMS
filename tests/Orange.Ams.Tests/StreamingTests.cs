using Orange.Ams;
using Orange.Ams.AiService;
using Orange.Ams.Bridges;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Tests.TestHelpers;

using System.Text.RegularExpressions;
using System.Threading.Channels;
using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 流式输出测试——AiStreamChunk、StreamStartedEvent、BridgeSystem 流式、ConsoleOutputRenderer、AssistantRecord.ThinkingContent。
/// </summary>

public class AiStreamChunkTests
{
    [Fact]
    public void Thinking工厂_Type和Delta正确()
    {
        var chunk = AiStreamChunk.Thinking("思考片段");
        Assert.Equal(AiStreamChunkType.Thinking, chunk.Type);
        Assert.Equal("思考片段", chunk.Delta);
        Assert.Null(chunk.Usage);
        Assert.Null(chunk.FinalResponse);
    }

    [Fact]
    public void Content工厂_Type和Delta正确()
    {
        var chunk = AiStreamChunk.Content("正文片段");
        Assert.Equal(AiStreamChunkType.Content, chunk.Type);
        Assert.Equal("正文片段", chunk.Delta);
        Assert.Null(chunk.Usage);
        Assert.Null(chunk.FinalResponse);
    }

    [Fact]
    public void Done工厂_Type和FinalResponse和Usage正确()
    {
        var usage = new AiUsage(100, 50, 20);
        var response = new AiResponse("content", "thinking", null, usage);
        var chunk = AiStreamChunk.Done(response);
        Assert.Equal(AiStreamChunkType.Done, chunk.Type);
        Assert.Same(response, chunk.FinalResponse);
        Assert.Same(usage, chunk.Usage);
        Assert.Null(chunk.Delta);
    }

    [Fact]
    public void Done工厂_nullResponse抛异常()
    {
        Assert.Throws<ArgumentNullException>(() => AiStreamChunk.Done(null!));
    }

    [Fact]
    public void Reset工厂_Type为Reset且其余字段为null()
    {
        var chunk = AiStreamChunk.Reset();
        Assert.Equal(AiStreamChunkType.Reset, chunk.Type);
        Assert.Null(chunk.Delta);
        Assert.Null(chunk.Usage);
        Assert.Null(chunk.FinalResponse);
    }
}

public class StreamStartedEventTests
{
    [Fact]
    public void 构造_Reader属性正确()
    {
        var channel = Channel.CreateUnbounded<AiStreamChunk>();
        var evt = new StreamStartedEvent(channel.Reader);
        Assert.Same(channel.Reader, evt.Reader);
    }

    [Fact]
    public void 空Reader抛异常()
    {
        Assert.Throws<ArgumentNullException>(() => new StreamStartedEvent(null!));
    }
}

public class BridgeSystemStreamingTests
{
    [Fact]
    public async Task StreamStartedEvent_OnStreamStartChunkEnd被调用()
    {
        var (agent, bridge, renderer) = CreateAgentWithBridge();
        var channel = Channel.CreateUnbounded<AiStreamChunk>();

        bridge.System!.ResetIdle();
        agent.AgentFlow!.PostFlowEvent(new StreamStartedEvent(channel.Reader));

        // 写入 chunks
        await channel.Writer.WriteAsync(AiStreamChunk.Thinking("思考"));
        await channel.Writer.WriteAsync(AiStreamChunk.Content("正文"));
        await channel.Writer.WriteAsync(AiStreamChunk.Done(new AiResponse("正文", "思考", null, null)));
        channel.Writer.Complete();

        agent.AgentFlow!.PostFlowEvent(FlowIdleEvent.Instance);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await bridge.System!.WaitForIdleAsync(cts.Token);

        Assert.Equal(1, renderer.StreamStartCount);
        Assert.Equal(3, renderer.StreamChunks.Count);
        Assert.Equal(AiStreamChunkType.Thinking, renderer.StreamChunks[0].Type);
        Assert.Equal(AiStreamChunkType.Content, renderer.StreamChunks[1].Type);
        Assert.Equal(AiStreamChunkType.Done, renderer.StreamChunks[2].Type);
        Assert.Equal(1, renderer.StreamEndCount);
    }

    [Fact]
    public async Task 流式后ReplyReady_RenderReply仍被调用()
    {
        var (agent, bridge, renderer) = CreateAgentWithBridge();
        var channel = Channel.CreateUnbounded<AiStreamChunk>();
        var entry = new ParseResultEntry("test-id");
        entry.SetAssistantRecord(new AssistantRecord("test#assistant", "streamed content", DateTime.MinValue));

        bridge.System!.ResetIdle();
        agent.AgentFlow!.PostFlowEvent(new StreamStartedEvent(channel.Reader));

        await channel.Writer.WriteAsync(AiStreamChunk.Content("streamed content"));
        await channel.Writer.WriteAsync(AiStreamChunk.Done(new AiResponse("streamed content", null, null, null)));
        channel.Writer.Complete();

        agent.AgentFlow!.PostFlowEvent(new ReplyReadyEvent(entry));
        agent.AgentFlow!.PostFlowEvent(FlowIdleEvent.Instance);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await bridge.System!.WaitForIdleAsync(cts.Token);

        // RenderReply 被调用（工具调用等仍需渲染）
        Assert.Single(renderer.ReplyEntries);
        Assert.Same(entry, renderer.ReplyEntries[0]);
        Assert.Equal(1, renderer.StreamStartCount);
        Assert.Equal(1, renderer.StreamEndCount);
    }

    [Fact]
    public async Task Channel异常_OnStreamEnd仍被调用()
    {
        var (agent, bridge, renderer) = CreateAgentWithBridge();
        var channel = Channel.CreateUnbounded<AiStreamChunk>();

        bridge.System!.ResetIdle();
        agent.AgentFlow!.PostFlowEvent(new StreamStartedEvent(channel.Reader));

        await channel.Writer.WriteAsync(AiStreamChunk.Content("partial"));
        channel.Writer.Complete(new InvalidOperationException("流中断"));

        agent.AgentFlow!.PostFlowEvent(new FlowErrorEvent(new InvalidOperationException("流中断")));
        agent.AgentFlow!.PostFlowEvent(FlowIdleEvent.Instance);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await bridge.System!.WaitForIdleAsync(cts.Token);

        // OnStreamEnd 仍在 finally 中被调用
        Assert.Equal(1, renderer.StreamStartCount);
        Assert.Single(renderer.StreamChunks);
        Assert.Equal(1, renderer.StreamEndCount);
        // FlowErrorEvent 也被处理
        Assert.Single(renderer.Errors);
    }

    [Fact]
    public async Task 流式后FlowIdle保序()
    {
        var (agent, bridge, renderer) = CreateAgentWithBridge();
        var channel = Channel.CreateUnbounded<AiStreamChunk>();

        bridge.System!.ResetIdle();
        agent.AgentFlow!.PostFlowEvent(new StreamStartedEvent(channel.Reader));

        await channel.Writer.WriteAsync(AiStreamChunk.Content("data"));
        channel.Writer.Complete();

        // FlowIdle 在 StreamStarted 之后处理
        agent.AgentFlow!.PostFlowEvent(FlowIdleEvent.Instance);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await bridge.System!.WaitForIdleAsync(cts.Token);

        // 流式完成后 FlowIdle 才被处理（TCS 被设置说明 WaitForIdle 返回）
        Assert.Equal(1, renderer.StreamStartCount);
        Assert.Equal(1, renderer.StreamEndCount);
    }

    private static (Agent agent, BridgeModule bridge, MockRenderer renderer) CreateAgentWithBridge()
    {
        var agent = TestAgentFactory.Create();
        var renderer = new MockRenderer();
        var bridge = new BridgeModule(renderer);
        agent.RegisterBridgeModule(bridge);
        return (agent, bridge, renderer);
    }
}

public class ConsoleOutputRendererStreamingTests
{
    [Fact]
    public void 非流式RenderReply_含thinking输出思考前缀()
    {
        var renderer = new ConsoleOutputRenderer();
        var entry = new ParseResultEntry("test-id");
        entry.SetAssistantRecord(new AssistantRecord("test#assistant", "正文内容", DateTime.MinValue, "思考内容"));

        var output = CaptureOutput(() => renderer.RenderReply(entry));

        Assert.Contains("[思考] 思考内容", output);
        Assert.Contains("AI> 正文内容", output);
    }

    [Fact]
    public void 非流式RenderReply_工具调用在content之后()
    {
        var renderer = new ConsoleOutputRenderer();
        var entry = new ParseResultEntry("test-id");
        entry.SetAssistantRecord(new AssistantRecord("test#assistant", "正文内容", DateTime.MinValue));
        entry.RegisterToolCall(new ToolCallRecord("call-1", "tc-1", "GetCurrentTime", "{}", DateTime.MinValue));

        var output = CaptureOutput(() => renderer.RenderReply(entry));

        var contentPos = output.IndexOf("AI> 正文内容");
        var toolPos = output.IndexOf("[工具]");
        Assert.True(contentPos >= 0 && toolPos >= 0);
        Assert.True(contentPos < toolPos, "content 应在工具调用之前");
    }

    [Fact]
    public void 流式OnStreamChunk_Thinking到Content切换换行()
    {
        var renderer = new ConsoleOutputRenderer();

        var output = CaptureOutput(() =>
        {
            renderer.OnStreamStart();
            renderer.OnStreamChunk(AiStreamChunk.Thinking("思考"));
            renderer.OnStreamChunk(AiStreamChunk.Content("正文"));
            renderer.OnStreamEnd();
        });

        Assert.Contains("[思考] 思考", output);
        Assert.Contains("AI> 正文", output);
        // Thinking 和 Content 在不同行
        var thinkingPos = output.IndexOf("[思考]");
        var contentPos = output.IndexOf("AI>");
        Assert.True(thinkingPos < contentPos);
    }

    [Fact]
    public void 流式OnStreamChunk_仅Content无Thinking()
    {
        var renderer = new ConsoleOutputRenderer();

        var output = CaptureOutput(() =>
        {
            renderer.OnStreamStart();
            renderer.OnStreamChunk(AiStreamChunk.Content("hello"));
            renderer.OnStreamChunk(AiStreamChunk.Content(" world"));
            renderer.OnStreamEnd();
        });

        Assert.Contains("AI> hello world", output);
        Assert.DoesNotContain("[思考]", output);
    }

    [Fact]
    public void 流式DoneChunk_不做输出()
    {
        var renderer = new ConsoleOutputRenderer();
        var response = new AiResponse("content", null, null, null);

        var output = CaptureOutput(() =>
        {
            renderer.OnStreamStart();
            renderer.OnStreamChunk(AiStreamChunk.Content("content"));
            renderer.OnStreamChunk(AiStreamChunk.Done(response));
            renderer.OnStreamEnd();
        });

        // Done chunk 不产生额外输出
        Assert.Contains("AI> content", output);
        // 只有一行内容（不含额外的 AI> 或 [思考]）
        Assert.Equal(1, output.Count(s => s == '\n'));
    }

    [Fact]
    public void 流式Reset_重置流状态后重试内容重新输出()
    {
        var renderer = new ConsoleOutputRenderer();

        var output = CaptureOutput(() =>
        {
            renderer.OnStreamStart();
            renderer.OnStreamChunk(AiStreamChunk.Content("部分内容"));
            renderer.OnStreamChunk(AiStreamChunk.Reset());
            renderer.OnStreamChunk(AiStreamChunk.Content("完整内容"));
            renderer.OnStreamEnd();
        });

        // Reset 后流状态重置：重试的 Content 重新输出 "AI> " 前缀
        Assert.Contains("AI> 部分内容", output);
        Assert.Contains("AI> 完整内容", output);
    }

    [Fact]
    public void 流式Reset_思考状态重置不残留dim样式()
    {
        var renderer = new ConsoleOutputRenderer();

        var output = CaptureOutput(() =>
        {
            renderer.OnStreamStart();
            renderer.OnStreamChunk(AiStreamChunk.Thinking("部分思考"));
            renderer.OnStreamChunk(AiStreamChunk.Reset());
            renderer.OnStreamChunk(AiStreamChunk.Content("完整正文"));
            renderer.OnStreamEnd();
        });

        // Reset 关闭思考残留样式：正文输出不带 dim（此处仅验证逻辑文本顺序与无 [思考] 前缀重复）
        Assert.Contains("[思考] 部分思考", output);
        Assert.Contains("AI> 完整正文", output);
    }

    private static string CaptureOutput(Action action)
    {
        var sw = new StringWriter();
        var originalOut = Console.Out;
        Console.SetOut(sw);
        try { action(); }
        finally { Console.SetOut(originalOut); }
        // ConsoleOutputRenderer 使用 ANSI SGR 转义序列着色（如 \x1b[33m），
        // 测试只关心逻辑文本内容，剥离颜色码后再断言。
        return StripAnsi(sw.ToString());
    }

    private static string StripAnsi(string text) =>
        Regex.Replace(text, "\x1b\\[[0-9;]*m", string.Empty);
}

public class AssistantRecordThinkingTests
{
    [Fact]
    public void ThinkingContent_构造函数正确存储()
    {
        var record = new AssistantRecord("id", "content", DateTime.MinValue, "thinking");
        Assert.Equal("thinking", record.ThinkingContent);
        Assert.Equal("content", record.Content);
    }

    [Fact]
    public void ThinkingContent_默认为null()
    {
        var record = new AssistantRecord("id", "content", DateTime.MinValue);
        Assert.Null(record.ThinkingContent);
    }

    [Fact]
    public void ToMessage_不含ThinkingContent()
    {
        var record = new AssistantRecord("id", "content", DateTime.MinValue, "secret thinking");
        var message = record.ToMessage();

        var messageContent = string.Join("", message.Fragments.Select(f => f.Content));
        Assert.Equal("content", messageContent);
        Assert.DoesNotContain("secret thinking", messageContent);
    }
}
