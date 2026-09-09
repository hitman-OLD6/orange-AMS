#if false
// ==================================================================
//  封存：async_exec 工具测试（简化模型已移除 async_exec 工具）
//  原逻辑：验证 ApplyAsyncMark 标记 + 可见性。
//  简化后：async_exec 工具已封存，同一次回复的所有 tool_call 共享同一 auto layer。
// ==================================================================

using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// async_exec 工具测试（ADR 0026）--验证 ApplyAsyncMark 标记 + 可见性。
/// </summary>
public class AsyncExecTests
{
    private static ToolCallHandle CreateHandle(string toolCallId = "tc-1")
    {
        var entry = new Orange.Ams.Context.ParseResultEntry("build-1");
        return new ToolCallHandle(toolCallId, "func", "{}", entry, TimeSpan.FromSeconds(60));
    }

    [Fact]
    public void ApplyAsyncMark_layer不存在返回Error()
    {
        var agent = TestAgentFactory.Create();
        var result = AsyncExecTool.ApplyAsyncMark("nonexistent", agent);

        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("不存在", result.ErrorMessage!);
    }

    [Fact]
    public void ApplyAsyncMark_未完成layer标记IsAsync为true()
    {
        var registry = new ToolRegistryModule();
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);

        string layerId = registry.AllocateLayer();
        registry.RegisterToolCall(layerId, CreateHandle("tc-1"));

        var result = AsyncExecTool.ApplyAsyncMark(layerId, agent);

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("marked", result.ResultJson);

        var state = registry.GetLayerState(layerId);
        Assert.True(state!.IsAsync);
    }

    [Fact]
    public void ApplyAsyncMark_已完成layer幂等返回ignored()
    {
        var registry = new ToolRegistryModule();
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);

        string layerId = registry.AllocateLayer();
        registry.RegisterToolCall(layerId, CreateHandle("tc-1"));
        registry.IncrementCompleted(layerId); // 标记完成

        var result = AsyncExecTool.ApplyAsyncMark(layerId, agent);

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("already complete", result.ResultJson);
    }

    [Fact]
    public void ApplyAsyncMark_空layer参数返回Error()
    {
        var agent = TestAgentFactory.Create();
        var result = AsyncExecTool.ApplyAsyncMark("", agent);

        Assert.Equal(ToolResultStatus.Error, result.Status);
    }

    [Fact]
    public void 可见性_无ToolResultRecord时async_exec不可见()
    {
        var registry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(registry.Register);
        scanner.ScanType(typeof(AsyncExecTool));
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);

        var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();

        // 无对话记录 -> async_exec 不可见
        Assert.DoesNotContain(visible, t => t.Name == "async_exec");
    }

    [Fact]
    public void 可见性_有ToolResultRecord时async_exec可见()
    {
        var registry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(registry.Register);
        scanner.ScanType(typeof(AsyncExecTool));
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);

        // 模拟一次工具调用产生 ToolResultRecord（写入 ParseResultEntry 到 ConversationModule）
        var entry = new Orange.Ams.Context.ParseResultEntry("build-1");
        var call = new Orange.Ams.Context.Records.ToolCallRecord("build-1#call-tc1", "tc1", "echo", "{}", DateTime.MinValue);
        entry.RegisterToolCall(call);
        entry.SetToolResult("tc1", new Orange.Ams.Context.Records.ToolResultRecord(
            "build-1#result-tc1", "tc1", "\"ok\"", ToolResultStatus.Success, DateTime.MinValue));
        agent.Conversation!.AddEntry(entry);

        var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();

        // 有 ToolResultRecord -> async_exec 可见
        Assert.Contains(visible, t => t.Name == "async_exec");
    }

    [Fact]
    public void 可见性_async_exec不注入layer协议参数()
    {
        var registry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(registry.Register);
        scanner.ScanType(typeof(AsyncExecTool));
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);

        // 产生 ToolResultRecord 使 async_exec 可见
        var entry = new Orange.Ams.Context.ParseResultEntry("build-1");
        entry.RegisterToolCall(new Orange.Ams.Context.Records.ToolCallRecord("id", "tc1", "echo", "{}", DateTime.MinValue));
        entry.SetToolResult("tc1", new Orange.Ams.Context.Records.ToolResultRecord("rid", "tc1", "\"ok\"", ToolResultStatus.Success, DateTime.MinValue));
        agent.Conversation!.AddEntry(entry);

        var asyncTool = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools()
            .First(t => t.Name == "async_exec");

        // async_exec 的 layer 是业务参数（方法签名自带），不注入协议 layer
        // 只有一个 layer 参数（业务参数），不是协议注入的
        Assert.Single(asyncTool.Parameters);
        Assert.Equal("layer", asyncTool.Parameters[0].Name);
    }
}
#endif
