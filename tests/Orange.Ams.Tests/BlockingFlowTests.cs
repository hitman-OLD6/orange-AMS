using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 阻塞流程信号测试（ADR 0026）——验证 ToolExecutionSystem 在 layer 完成时投递 LayerCompleteSignal，
/// 异步 layer 完成不投递。
/// </summary>
public class BlockingFlowTests
{
    private static ToolFunction CreateEchoTool(string name = "echo")
    {
        return new ToolFunctionFromDelegate(
            "test",
            name,
            "回显工具",
            new List<ToolParameter>
            {
                new("msg", "消息", typeof(string)),
            },
            typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, $"\"{ctx.GetArgument<string>("msg")}\"")));
    }

    private static ToolCallHandle CreateHandle(string toolCallId, string functionName, string args, ParseResultEntry entry)
    {
        // 注册 ToolCallRecord 到 entry（ToolExecutionSystem 后执行阶段调 SetToolResult 需要先注册）
        entry.RegisterToolCall(new ToolCallRecord(
            $"{entry.BuildId}#call-{toolCallId}", toolCallId, functionName, args, DateTime.MinValue));
        return new ToolCallHandle(toolCallId, functionName, args, entry, CancellationToken.None, TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task 单个工具完成_投递LayerCompleteSignal()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool());
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var execSystem = agent.ToolRegistry!.ExecutionSystem!;

        var entry = new ParseResultEntry("build-1");
        string layerId = registry.AllocateLayer();
        var handle = CreateHandle("tc-1", "test_echo", """{"msg":"hi"}""", entry);
        registry.RegisterToolCall(layerId, handle);

        execSystem.ExecuteLayer(layerId, agent);
        await handle.Tcs.Task;

        // 阻塞 layer 全部完成 → 投递一次 LayerCompleteSignal
        Assert.True(await agent.AgentFlow!.Reader.WaitToReadAsync(CancellationToken.None));
        var signal = await agent.AgentFlow!.Reader.ReadAsync(CancellationToken.None);
        var layerSignal = Assert.IsType<LayerCompleteSignal>(signal);
        Assert.Equal(layerId, layerSignal.LayerId);
    }

    [Fact]
    public async Task 多个工具_仅全部完成时投递一次()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool("echo1"));
        registry.Register(CreateEchoTool("echo2"));
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var execSystem = agent.ToolRegistry!.ExecutionSystem!;

        var entry = new ParseResultEntry("build-1");
        string layerId = registry.AllocateLayer();
        var h1 = CreateHandle("tc-1", "echo1", """{"msg":"a"}""", entry);
        var h2 = CreateHandle("tc-2", "echo2", """{"msg":"b"}""", entry);
        registry.RegisterToolCall(layerId, h1);
        registry.RegisterToolCall(layerId, h2);

        execSystem.ExecuteLayer(layerId, agent);
        await Task.WhenAll(h1.Tcs.Task, h2.Tcs.Task);

        // 只投递一次 LayerCompleteSignal（layer 级，非 tool 级）
        Assert.True(await agent.AgentFlow!.Reader.WaitToReadAsync(CancellationToken.None));
        var signal = await agent.AgentFlow!.Reader.ReadAsync(CancellationToken.None);
        Assert.IsType<LayerCompleteSignal>(signal);

        // 无更多信号
        Assert.False(agent.AgentFlow!.Reader.TryRead(out _));
    }

    [Fact]
    public async Task 异步layer完成_不投递LayerCompleteSignal()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool());
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var execSystem = agent.ToolRegistry!.ExecutionSystem!;

        var entry = new ParseResultEntry("build-1");
        string layerId = registry.AllocateLayer();
        var handle = CreateHandle("tc-1", "test_echo", """{"msg":"hi"}""", entry);
        registry.RegisterToolCall(layerId, handle);

        // 标记为异步 layer
        registry.GetLayerState(layerId)!.IsAsync = true;

        execSystem.ExecuteLayer(layerId, agent);
        await handle.Tcs.Task;

        // 异步 layer 完成不投递信号——Channel 应为空
        await Task.Delay(100);
        while (agent.AgentFlow!.Reader.TryRead(out var sig))
        {
            Assert.IsNotType<LayerCompleteSignal>(sig);
        }
    }

    [Fact]
    public async Task 异步layer完成_结果仍写入ToolResultRecord()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool());
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var execSystem = agent.ToolRegistry!.ExecutionSystem!;

        var entry = new ParseResultEntry("build-1");
        var callRecord = new ToolCallRecord("build-1#call-tc1", "tc-1", "test_echo", """{"msg":"hi"}""", DateTime.MinValue);
        entry.RegisterToolCall(callRecord);
        // 写 pending
        entry.SetToolResult("tc-1", ToolResult.Pending("tc-1").ProduceResultRecord(entry.BuildId, DateTime.MinValue));

        string layerId = registry.AllocateLayer();
        var handle = CreateHandle("tc-1", "test_echo", """{"msg":"hi"}""", entry);
        registry.RegisterToolCall(layerId, handle);
        registry.GetLayerState(layerId)!.IsAsync = true;

        execSystem.ExecuteLayer(layerId, agent);
        await handle.Tcs.Task;

        // 异步 layer 工具结果仍写入（pending→final）
        var records = entry.GetToolRecords();
        Assert.Equal(ToolResultStatus.Success, records[0].Result!.Status);
    }
}
