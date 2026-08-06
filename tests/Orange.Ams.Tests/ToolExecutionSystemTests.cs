using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// ToolExecutionSystem 单元测试——验证工具执行流程和三段式错误处理。
/// </summary>
public class ToolExecutionSystemTests
{
    private static ToolCallHandle CreateHandle(
        string toolCallId,
        string functionName,
        string argumentsJson,
        ParseResultEntry entry,
        CancellationToken ct = default)
    {
        var callRecord = new ToolCallRecord(
            $"{entry.BuildId}#call-{toolCallId}",
            toolCallId,
            functionName,
            argumentsJson,
            DateTime.MinValue);
        entry.RegisterToolCall(callRecord);
        return new ToolCallHandle(toolCallId, functionName, argumentsJson, entry, ct, TimeSpan.FromSeconds(60));
    }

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

    private static ToolFunction CreateThrowingTool(string name = "thrower")
    {
        return new ToolFunctionFromDelegate(
            "test",
            name,
            "抛异常工具",
            new List<ToolParameter>(),
            typeof(string),
            (ctx, ct) => throw new InvalidOperationException("故意抛出"));
    }

    private static ToolExecutionSystem CreateExecSystem(ToolRegistryModule registry, Agent agent)
    {
        // 优先使用 agent 内已创建的 ExecutionSystem（通过强类型属性）
        return agent.ToolRegistry!.ExecutionSystem ?? new ToolExecutionSystem(registry, agent);
    }

    [Fact]
    public async Task ExecuteLayer_单个工具执行成功()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool());
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var execSystem = CreateExecSystem(registry, agent);

        var entry = new ParseResultEntry("build-1");
        string layerId = registry.AllocateLayer();
        var handle = CreateHandle("tc-1", "test_echo", """{"msg":"hello"}""", entry);
        registry.RegisterToolCall(layerId, handle);

        execSystem.ExecuteLayer(layerId, agent);

        var result = await handle.Tcs.Task;
        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("hello", result.ResultJson);
    }

    [Fact]
    public async Task ExecuteLayer_多个工具并发执行()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool("test_echo1"));
        registry.Register(CreateEchoTool("test_echo2"));
        registry.Register(CreateEchoTool("test_echo3"));
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var execSystem = CreateExecSystem(registry, agent);

        var entry = new ParseResultEntry("build-1");
        string layerId = registry.AllocateLayer();
        var h1 = CreateHandle("tc-1", "test_echo1", """{"msg":"a"}""", entry);
        var h2 = CreateHandle("tc-2", "test_echo2", """{"msg":"b"}""", entry);
        var h3 = CreateHandle("tc-3", "test_echo3", """{"msg":"c"}""", entry);
        registry.RegisterToolCall(layerId, h1);
        registry.RegisterToolCall(layerId, h2);
        registry.RegisterToolCall(layerId, h3);

        execSystem.ExecuteLayer(layerId, agent);

        // 等待全部完成
        await Task.WhenAll(h1.Tcs.Task, h2.Tcs.Task, h3.Tcs.Task);

        Assert.True(h1.Tcs.Task.IsCompleted);
        Assert.True(h2.Tcs.Task.IsCompleted);
        Assert.True(h3.Tcs.Task.IsCompleted);
    }

    [Fact]
    public async Task ExecuteLayer_工具未注册返回错误结果()
    {
        var registry = new ToolRegistryModule();
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var execSystem = CreateExecSystem(registry, agent);

        var entry = new ParseResultEntry("build-1");
        string layerId = registry.AllocateLayer();
        var handle = CreateHandle("tc-1", "nonexistent", "{}", entry);
        registry.RegisterToolCall(layerId, handle);

        execSystem.ExecuteLayer(layerId, agent);

        var result = await handle.Tcs.Task;
        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("未注册", result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteLayer_工具内抛异常转为错误结果()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateThrowingTool());
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var execSystem = CreateExecSystem(registry, agent);

        var entry = new ParseResultEntry("build-1");
        string layerId = registry.AllocateLayer();
        var handle = CreateHandle("tc-1", "test_thrower", "{}", entry);
        registry.RegisterToolCall(layerId, handle);

        execSystem.ExecuteLayer(layerId, agent);

        var result = await handle.Tcs.Task;
        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("故意抛出", result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteLayer_参数JSON格式错误返回错误结果()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool());
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var execSystem = CreateExecSystem(registry, agent);

        var entry = new ParseResultEntry("build-1");
        string layerId = registry.AllocateLayer();
        var handle = CreateHandle("tc-1", "test_echo", "invalid_json", entry);
        registry.RegisterToolCall(layerId, handle);

        execSystem.ExecuteLayer(layerId, agent);

        var result = await handle.Tcs.Task;
        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("参数解析失败", result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteLayer_完成后HandlePhase为Completed()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool());
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var execSystem = CreateExecSystem(registry, agent);

        var entry = new ParseResultEntry("build-1");
        string layerId = registry.AllocateLayer();
        var handle = CreateHandle("tc-1", "test_echo", """{"msg":"hi"}""", entry);
        registry.RegisterToolCall(layerId, handle);

        execSystem.ExecuteLayer(layerId, agent);

        await handle.Tcs.Task;
        Assert.Equal(ToolCallPhase.Completed, handle.Phase);
    }

    [Fact]
    public async Task ExecuteLayer_完成后layer不被清理()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool());
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var execSystem = CreateExecSystem(registry, agent);

        var entry = new ParseResultEntry("build-1");
        string layerId = registry.AllocateLayer();
        var handle = CreateHandle("tc-1", "test_echo", """{"msg":"hi"}""", entry);
        registry.RegisterToolCall(layerId, handle);

        execSystem.ExecuteLayer(layerId, agent);
        await handle.Tcs.Task;

        // layer 不手动移除，随 agent 实例销毁
        Assert.Single(registry.GetLayerHandles(layerId));
    }

    [Fact]
    public async Task ExecuteLayer_工具可访问Agent模块数据()
    {
        var registry = new ToolRegistryModule();
        var configModule = new Orange.Ams.ConfigModule();
        var manager = new Orange.Ams.AiService.AiServiceManager();
        var conversation = new Orange.Ams.ConversationModule();
        var contextManager = new Orange.Ams.ContextManagerModule();

        var options = new Orange.Ams.AgentOptions(
            configModule,
            RoleModule.CreateFrom(Orange.Ams.GeneralBusinessRole.Definition),
            new Orange.Ams.InstructionModule(),
            contextManager,
            conversation,
            new Orange.Ams.AiServiceModule(manager),
            registry,
            new Orange.Ams.DelegationHandlerModule(),


            new Orange.Ams.ArchiveModule(new InMemoryArchiveStore()),
            new Orange.Ams.AgentFlowModule());
        var agent = Orange.Ams.AgentBuilder.Create(options);

        // 注册一个访问 Agent.GetModule 的工具
        var accessTool = new ToolFunctionFromDelegate(
            "test",
            "access_agent",
            "访问 Agent 模块",
            new List<ToolParameter>(),
            typeof(string),
            (ctx, ct) =>
            {
                var config = ctx.Agent.GetModule<Orange.Ams.ConfigModule>();
                return Task.FromResult(ToolResult.Success(ctx.ToolCallId, $"\"{config != null}\""));
            });
        registry.Register(accessTool);

        var execSystem = CreateExecSystem(registry, agent);
        var entry = new ParseResultEntry("build-1");
        string layerId = registry.AllocateLayer();
        var handle = CreateHandle("tc-1", "test_access_agent", "{}", entry);
        registry.RegisterToolCall(layerId, handle);

        execSystem.ExecuteLayer(layerId, agent);

        var result = await handle.Tcs.Task;
        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("True", result.ResultJson);
    }
}
