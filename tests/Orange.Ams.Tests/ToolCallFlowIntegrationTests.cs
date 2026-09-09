using System.Text.Json;

using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 工具调用流程集成测试——端到端验证完整工具调用流程。
/// </summary>
public class ToolCallFlowIntegrationTests
{
    /// <summary>
    /// 模拟 ReplyParseSystem 的行为：创建 ParseResultEntry + Handle + 注册 layer。
    /// </summary>
    private static (ParseResultEntry entry, string layerId, List<ToolCallHandle> handles) SimulateReplyParse(
        ToolRegistryModule registry,
        string buildId,
        string assistantContent,
        params (string toolCallId, string functionName, string argumentsJson)[] toolCalls)
    {
        var entry = new ParseResultEntry(buildId);

        // 设置助手消息记录
        entry.SetAssistantRecord(new AssistantRecord($"{buildId}#assistant", assistantContent, DateTime.MinValue));

        // 分配 layer
        string layerId = registry.AllocateLayer();

        // 为每个 tool_call 创建 Handle
        var handles = new List<ToolCallHandle>();
        foreach (var (toolCallId, functionName, argumentsJson) in toolCalls)
        {
            var callRecord = new ToolCallRecord(
                $"{buildId}#call-{toolCallId}",
                toolCallId,
                functionName,
                argumentsJson,
                DateTime.MinValue);
            entry.RegisterToolCall(callRecord);

            var handle = new ToolCallHandle(toolCallId, functionName, argumentsJson, entry, TimeSpan.FromSeconds(60));
            registry.RegisterToolCall(layerId, handle);
            handles.Add(handle);
        }

        return (entry, layerId, handles);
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

    private static ToolExecutionSystem CreateExecSystem(ToolRegistryModule registry, Agent agent)
    {
        return agent.ToolRegistry!.ExecutionSystem ?? new ToolExecutionSystem(registry, agent);
    }

    [Fact]
    public async Task 完整流程_LLM响应含tool_call_执行工具_触发下一轮()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool());
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var execSystem = CreateExecSystem(registry, agent);

        // 模拟 ReplyParseSystem
        var (entry, layerId, handles) = SimulateReplyParse(
            registry, "build-1", "我来调用工具",
            ("tc-1", "test_echo", """{"msg":"hello"}"""));

        // 触发 ToolExecutionSystem
        execSystem.ExecuteLayer(layerId, agent);

        // 验证 Handle.TCS 完成
        var result = await handles[0].Tcs.Task;
        Assert.Equal(ToolResultStatus.Success, result.Status);

        // 验证 ToolResultRecord 写入 ParseResultEntry
        var toolRecords = entry.GetToolRecords();
        Assert.Single(toolRecords);
        Assert.NotNull(toolRecords[0].Result);

        // 验证 ToMessages 含 1 助手 + 1 tool_call + 1 tool_result
        var messages = entry.ToMessages();
        Assert.Equal(3, messages.Count);
        Assert.Contains("assistant", messages[0].Tags);
        Assert.Contains("tool_call", messages[1].Tags);
        Assert.Contains("tool_result", messages[2].Tags);
    }

    [Fact]
    public async Task 完整流程_多个tool_call并发执行_全部完成才唤醒()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool("echo1"));
        registry.Register(CreateEchoTool("echo2"));
        registry.Register(CreateEchoTool("echo3"));
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var execSystem = CreateExecSystem(registry, agent);

        var (entry, layerId, handles) = SimulateReplyParse(
            registry, "build-1", "调用多个工具",
            ("tc-1", "test_echo1", """{"msg":"a"}"""),
            ("tc-2", "test_echo2", """{"msg":"b"}"""),
            ("tc-3", "test_echo3", """{"msg":"c"}"""));

        execSystem.ExecuteLayer(layerId, agent);

        // 等待全部完成
        await Task.WhenAll(handles.Select(h => h.Tcs.Task));

        // 验证 3 个 TCS 全部完成
        Assert.True(handles.All(h => h.Tcs.Task.IsCompleted));

        // 验证 ParseResultEntry 含 1 助手 + 3 tool_call + 3 tool_result
        var messages = entry.ToMessages();
        Assert.Equal(7, messages.Count);
    }

    [Fact]
    public async Task 完整流程_工具执行错误_错误结果写入ParseResultEntry()
    {
        var registry = new ToolRegistryModule();
        var throwTool = new ToolFunctionFromDelegate(
            "test",
            "thrower",
            "抛异常工具",
            new List<ToolParameter>(),
            typeof(string),
            (ctx, ct) => throw new InvalidOperationException("故意抛出"));
        registry.Register(throwTool);
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var execSystem = CreateExecSystem(registry, agent);

        var (entry, layerId, handles) = SimulateReplyParse(
            registry, "build-1", "调用会失败的工具",
            ("tc-1", "test_thrower", "{}"));

        execSystem.ExecuteLayer(layerId, agent);

        var result = await handles[0].Tcs.Task;
        Assert.Equal(ToolResultStatus.Error, result.Status);

        var toolRecords = entry.GetToolRecords();
        Assert.Equal(ToolResultStatus.Error, toolRecords[0].Result!.Status);

        // 验证 ParseResultEntry 含错误 tool_result
        var messages = entry.ToMessages();
        Assert.Equal(3, messages.Count);
        Assert.Contains("tool_result", messages[2].Tags);
    }

    [Fact]
    public void 完整流程_无tool_call_本轮结束()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool());

        // 模拟 LLM 响应无 tool_call
        var entry = new ParseResultEntry("build-1");
        entry.SetAssistantRecord(new AssistantRecord("build-1#assistant", "纯文本回复", DateTime.MinValue));

        // 不创建 Handle，不触发 ToolExecutionSystem
        var messages = entry.ToMessages();
        Assert.Single(messages);
        Assert.Contains("assistant", messages[0].Tags);
    }

    [Fact]
    public async Task 完整流程_可见性过滤_只执行可见工具()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool("a"));
        registry.Register(CreateEchoTool("b"));
        registry.Register(CreateEchoTool("c"));
        registry.RegisterVisibilityContributor(new MockToolVisibilityContributor("test_a", "test_b"));

        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var regSystem = agent.ToolRegistry!.RegistrySystem!;
        var visible = regSystem.GetVisibleTools();
        Assert.Equal(2, visible.Count);

        // c 不在可见集中
        var execSystem = CreateExecSystem(registry, agent);

        var (entry, layerId, handles) = SimulateReplyParse(
            registry, "build-1", "调用工具",
            ("tc-1", "test_a", """{"msg":"hi"}"""));

        execSystem.ExecuteLayer(layerId, agent);

        var result = await handles[0].Tcs.Task;
        Assert.Equal(ToolResultStatus.Success, result.Status);
    }

    [Fact]
    public async Task 完整流程_反射扫描注册_执行工具()
    {
        var registry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(registry.Register);
        scanner.ScanType(typeof(SampleTools));

        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var execSystem = CreateExecSystem(registry, agent);

        var (entry, layerId, handles) = SimulateReplyParse(
            registry, "build-1", "调用反射注册的工具",
            ("tc-1", "test_Add", """{"a":10,"b":20}"""));

        execSystem.ExecuteLayer(layerId, agent);

        var result = await handles[0].Tcs.Task;
        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("30", result.ResultJson);
    }

    [Fact]
    public void 完整流程_ConversationRecord转Message_标签正确()
    {
        var buildId = "build-1";

        var assistantRecord = new AssistantRecord($"{buildId}#assistant", "助手消息", DateTime.MinValue);
        var userRecord = new UserRecord($"{buildId}#user", "用户消息", DateTime.MinValue);
        var callRecord = new ToolCallRecord($"{buildId}#call-tc1", "tc1", "func", "{}", DateTime.MinValue);
        var resultRecord = new ToolResultRecord($"{buildId}#result-tc1", "tc1", "\"ok\"", ToolResultStatus.Success, DateTime.MinValue);

        Assert.Contains("assistant", assistantRecord.ToMessage().Tags);
        Assert.Contains("user", userRecord.ToMessage().Tags);
        Assert.Contains("tool_call", callRecord.ToMessage().Tags);
        Assert.Contains("tool_result", resultRecord.ToMessage().Tags);
    }

    [Fact]
    public void 完整流程_ToolCallRecord转Message_设置ToolCalls字段()
    {
        var buildId = "build-1";
        var callRecord = new ToolCallRecord($"{buildId}#call-tc1", "tc1", "func", """{"x":1}""", DateTime.MinValue);

        var message = callRecord.ToMessage();
        Assert.NotNull(message.ToolCalls);
        Assert.Single(message.ToolCalls!);
        Assert.Equal("tc1", message.ToolCalls![0].Id);
        Assert.Equal("func", message.ToolCalls![0].FunctionName);
        Assert.Equal("""{"x":1}""", message.ToolCalls![0].ArgumentsJson);
    }

    [Fact]
    public void 完整流程_ToolResultRecord转Message_设置ToolCallId字段()
    {
        var buildId = "build-1";
        var resultRecord = new ToolResultRecord($"{buildId}#result-tc1", "tc1", "\"ok\"", ToolResultStatus.Success, DateTime.MinValue);

        var message = resultRecord.ToMessage();
        Assert.Equal("tc1", message.ToolCallId);
    }

    [Fact]
    public void 完整流程_schema序列化_不含layer()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool("a"));
        registry.Register(CreateEchoTool("b"));
        registry.RegisterVisibilityContributor(new MockToolVisibilityContributor("a", "b"));

        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var regSystem = agent.ToolRegistry!.RegistrySystem!;
        var visible = regSystem.GetVisibleTools();

        // 简化模型：验证工具 schema 不含 layer 参数
        foreach (var tool in visible)
        {
            using var doc = JsonDocument.Parse(tool.FunctionSchema.GetRawText());
            var props = doc.RootElement
                .GetProperty("function")
                .GetProperty("parameters")
                .GetProperty("properties");
            Assert.False(props.TryGetProperty("layer", out _));
        }
    }
}
