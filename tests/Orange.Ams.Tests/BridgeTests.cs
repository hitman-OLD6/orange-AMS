using Orange.Ams;
using Orange.Ams.AiService;
using Orange.Ams.Bridges;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Tests.TestHelpers;

using System.Threading.Tasks.Dataflow;
using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 桥接层测试——FlowEvent 体系、AgentFlowModule 扩展、BridgeSystem 事件循环、RegisterBridgeModule。
/// </summary>

public class FlowEventTests
{
    [Fact]
    public void ReplyReadyEvent_构造_Entry属性正确()
    {
        var entry = new ParseResultEntry("test-id");
        var evt = new ReplyReadyEvent(entry);
        Assert.Same(entry, evt.Entry);
    }

    [Fact]
    public void ReplyReadyEvent_空Entry_抛异常()
    {
        Assert.Throws<ArgumentNullException>(() => new ReplyReadyEvent(null!));
    }

    [Fact]
    public void FlowIdleEvent_单例一致()
    {
        Assert.Same(FlowIdleEvent.Instance, FlowIdleEvent.Instance);
    }

    [Fact]
    public void FlowErrorEvent_构造_Error属性正确()
    {
        var ex = new InvalidOperationException("test");
        var evt = new FlowErrorEvent(ex);
        Assert.Same(ex, evt.Error);
    }

    [Fact]
    public void FlowErrorEvent_空Error_抛异常()
    {
        Assert.Throws<ArgumentNullException>(() => new FlowErrorEvent(null!));
    }
}

public class AgentFlowModuleExtensionTests
{
    [Fact]
    public async Task SubmitUserInput_投递后Channel收到UserInputSignal()
    {
        var agent = TestAgentFactory.Create();
        agent.AgentFlow!.SubmitUserInput("hello");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.True(await agent.AgentFlow!.Reader.WaitToReadAsync(cts.Token));
        Assert.True(agent.AgentFlow!.Reader.TryRead(out var signal));
        var userInput = Assert.IsType<UserInputSignal>(signal);
        Assert.Equal("hello", userInput.Content);
    }

    [Fact]
    public async Task PostFlowEvent_调用后BroadcastBlock收到事件()
    {
        var agent = TestAgentFactory.Create();
        var received = new List<FlowEvent>();
        var targetBlock = new ActionBlock<FlowEvent>(received.Add);
        agent.AgentFlow!.EventBlock.LinkTo(targetBlock);

        agent.AgentFlow!.PostFlowEvent(FlowIdleEvent.Instance);

        // 等待 ActionBlock 处理
        await Task.Delay(200);
        targetBlock.Complete();
        await targetBlock.Completion;

        Assert.Single(received);
        Assert.Same(FlowIdleEvent.Instance, received[0]);
    }

    [Fact]
    public void EventBlock_返回有效ISourceBlock()
    {
        var agent = TestAgentFactory.Create();
        Assert.NotNull(agent.AgentFlow!.EventBlock);
    }
}

public class BridgeSystemTests
{
    [Fact]
    public async Task ReplyReadyEvent_Renderer被调用()
    {
        var (agent, bridge, renderer) = CreateAgentWithBridge();
        var entry = new ParseResultEntry("test-id");
        entry.SetAssistantRecord(new AssistantRecord("test#assistant", "hello", DateTime.MinValue));

        bridge.System!.ResetIdle();
        agent.AgentFlow!.PostFlowEvent(new ReplyReadyEvent(entry));
        agent.AgentFlow!.PostFlowEvent(FlowIdleEvent.Instance);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await bridge.System!.WaitForIdleAsync(cts.Token);

        Assert.Single(renderer.ReplyEntries);
        Assert.Same(entry, renderer.ReplyEntries[0]);
    }

    [Fact]
    public async Task FlowIdleEvent_WaitForIdleAsync完成()
    {
        var (agent, bridge, _) = CreateAgentWithBridge();

        bridge.System!.ResetIdle();
        agent.AgentFlow!.PostFlowEvent(FlowIdleEvent.Instance);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await bridge.System!.WaitForIdleAsync(cts.Token);
        // 未抛异常即通过
    }

    [Fact]
    public async Task FlowErrorEvent_RendererError被调用()
    {
        var (agent, bridge, renderer) = CreateAgentWithBridge();
        var ex = new InvalidOperationException("test error");

        bridge.System!.ResetIdle();
        agent.AgentFlow!.PostFlowEvent(new FlowErrorEvent(ex));
        agent.AgentFlow!.PostFlowEvent(FlowIdleEvent.Instance);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await bridge.System!.WaitForIdleAsync(cts.Token);

        Assert.Single(renderer.Errors);
        Assert.Same(ex, renderer.Errors[0]);
    }

    [Fact]
    public async Task 多个事件保序_ReplyReady123然后Idle()
    {
        var (agent, bridge, renderer) = CreateAgentWithBridge();

        var entries = new[]
        {
            new ParseResultEntry("test-1"),
            new ParseResultEntry("test-2"),
            new ParseResultEntry("test-3"),
        };
        foreach (var e in entries)
            e.SetAssistantRecord(new AssistantRecord($"{e.BuildId}#assistant", $"reply-{e.BuildId}", DateTime.MinValue));

        bridge.System!.ResetIdle();
        foreach (var e in entries)
            agent.AgentFlow!.PostFlowEvent(new ReplyReadyEvent(e));
        agent.AgentFlow!.PostFlowEvent(FlowIdleEvent.Instance);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await bridge.System!.WaitForIdleAsync(cts.Token);

        Assert.Equal(3, renderer.ReplyEntries.Count);
        Assert.Same(entries[0], renderer.ReplyEntries[0]);
        Assert.Same(entries[1], renderer.ReplyEntries[1]);
        Assert.Same(entries[2], renderer.ReplyEntries[2]);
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

public class RegisterBridgeModuleTests
{
    [Fact]
    public void 挂载后GetModule返回实例()
    {
        var agent = TestAgentFactory.Create();
        var bridge = new BridgeModule(new MockRenderer());
        agent.RegisterBridgeModule(bridge);

        var found = agent.GetModule<BridgeModule>();
        Assert.Same(bridge, found);
    }

    [Fact]
    public void 挂载后BridgeSystem已创建()
    {
        var agent = TestAgentFactory.Create();
        var bridge = new BridgeModule(new MockRenderer());
        agent.RegisterBridgeModule(bridge);

        Assert.NotNull(bridge.System);
    }

    [Fact]
    public async Task 挂载后Dataflow链接已建立()
    {
        var agent = TestAgentFactory.Create();
        var renderer = new MockRenderer();
        var bridge = new BridgeModule(renderer);
        agent.RegisterBridgeModule(bridge);

        var entry = new ParseResultEntry("test-id");
        entry.SetAssistantRecord(new AssistantRecord("test#assistant", "hello", DateTime.MinValue));

        bridge.System!.ResetIdle();
        agent.AgentFlow!.PostFlowEvent(new ReplyReadyEvent(entry));
        agent.AgentFlow!.PostFlowEvent(FlowIdleEvent.Instance);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await bridge.System!.WaitForIdleAsync(cts.Token);

        Assert.Single(renderer.ReplyEntries);
    }
}

/// <summary>测试用 mock renderer——记录所有渲染调用。</summary>
internal sealed class MockRenderer : IOutputRenderer
{
    public List<ParseResultEntry> ReplyEntries { get; } = new();
    public List<Exception> Errors { get; } = new();
    public List<AiStreamChunk> StreamChunks { get; } = new();
    public int StreamStartCount { get; private set; }
    public int StreamEndCount { get; private set; }

    public void RenderReply(ParseResultEntry entry) => ReplyEntries.Add(entry);
    public void RenderError(Exception error) => Errors.Add(error);
    public void OnStreamStart() => StreamStartCount++;
    public void OnStreamChunk(AiStreamChunk chunk) => StreamChunks.Add(chunk);
    public void OnStreamEnd() => StreamEndCount++;
}
