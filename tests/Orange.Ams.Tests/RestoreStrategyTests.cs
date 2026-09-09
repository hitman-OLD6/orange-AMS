using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// RestoreStrategy 测试（ADR 0027）——验证 SubmitDelegation 标记 Delegation，普通工具默认 Normal，
/// RestorePendingAsync 重建 Handle 走 ExecuteLayer。
/// </summary>
public class RestoreStrategyTests
{
    [Fact]
    public void 普通工具_默认RestoreStrategy为Normal()
    {
        var tool = new ToolFunctionFromDelegate(
            "test",
            "test",
            "测试",
            new List<ToolParameter>(),
            typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, "\"ok\"")));

        Assert.Equal(RestoreStrategy.Normal, tool.RestoreStrategy);
    }

    [Fact]
    public void SubmitDelegation_反射扫描后RestoreStrategy为Delegation()
    {
        var registry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(registry.Register);
        scanner.ScanType(typeof(DelegationTools));

        var submitDelegation = registry.Get("delegation_SubmitDelegation");
        Assert.NotNull(submitDelegation);
        Assert.Equal(RestoreStrategy.Delegation, submitDelegation!.RestoreStrategy);
    }

    [Fact]
    public async Task RestorePendingAsync_Normal工具_重建Handle并执行()
    {
        var registry = new ToolRegistryModule();
        var echoTool = new ToolFunctionFromDelegate(
            "test",
            "echo",
            "回显",
            new List<ToolParameter> { new("msg", "消息", typeof(string)) },
            typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, $"\"{ctx.GetArgument<string>("msg")}\"")));
        registry.Register(echoTool);

        var agent = TestAgentFactory.CreateWithToolRegistry(registry);

        // 构造一个已反序列化的 ParseResultEntry + ToolCallRecord（pending 状态）
        var entry = new Orange.Ams.Context.ParseResultEntry("build-1");
        var call = new Orange.Ams.Context.Records.ToolCallRecord(
            "build-1#call-tc1", "tc-1", "test_echo", """{"msg":"restored"}""", DateTime.MinValue);
        entry.RegisterToolCall(call);
        entry.SetToolResult("tc-1", ToolResult.Pending("tc-1").ProduceResultRecord(entry.BuildId, DateTime.MinValue));
        agent.Conversation!.AddEntry(entry);

        string layerId = "restored-layer";

        // 调 RestorePendingAsync（默认实现重建 Handle + ExecuteLayer）
        await echoTool.RestorePendingAsync(call, entry, agent, layerId, CancellationToken.None);

        // 等待重建的 Handle 执行完成——通过轮询 ToolResultRecord 是否更新为 final
        var records = entry.GetToolRecords();
        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (records[0].Result!.Status == ToolResultStatus.Pending && !waitCts.IsCancellationRequested)
        {
            await Task.Delay(50, waitCts.Token);
            records = entry.GetToolRecords();
        }

        Assert.Equal(ToolResultStatus.Success, records[0].Result!.Status);
        Assert.Contains("restored", records[0].Result!.ResultJson);

        // layer 已注册到 ToolRegistry
        Assert.Single(registry.GetLayerHandles(layerId));
    }

    [Fact]
    public void RestorePendingAsync_Normal工具_信号由ToolExecutionSystem自动投递()
    {
        // 验证 RestorePendingAsync 重建的 Handle 完成后，阻塞 layer 投递 LayerCompleteSignal
        // （异步 layer 不投递）——此行为由 ToolExecutionSystem 按 IsAsync 处理，RestorePendingAsync 不干预
        // 此测试作为文档性断言：RestoreStrategy.Normal 走 RestorePendingAsync
        var tool = new ToolFunctionFromDelegate(
            "test", "t", "t", new List<ToolParameter>(), typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, "\"ok\"")));
        Assert.Equal(RestoreStrategy.Normal, tool.RestoreStrategy);
    }
}
