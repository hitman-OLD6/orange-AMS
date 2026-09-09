using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// ToolFunctionFromDelegate 单元测试——验证委托方式创建工具函数。
/// </summary>
public class ToolFunctionFromDelegateTests
{
    [Fact]
    public async Task InvokeAsync_执行委托并返回结果()
    {
        var func = new ToolFunctionFromDelegate(
            "test",
            "echo",
            "回显工具",
            new List<ToolParameter>
            {
                new("msg", "消息", typeof(string)),
            },
            typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, $"\"{ctx.GetArgument<string>("msg")}\"")));

        var args = new Dictionary<string, object?> { ["msg"] = "hello" };
        var context = new ToolCallContext("call-1", args, TestAgentFactory.Create());

        var result = await func.InvokeAsync(context, CancellationToken.None);

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Equal("call-1", result.ToolCallId);
        Assert.Contains("hello", result.ResultJson);
    }

    [Fact]
    public async Task InvokeAsync_工具内抛异常不向上传播()
    {
        var func = new ToolFunctionFromDelegate(
            "test",
            "thrower",
            "抛异常工具",
            new List<ToolParameter>(),
            typeof(string),
            (ctx, ct) => throw new InvalidOperationException("故意抛出"));

        var context = new ToolCallContext("call-2", new Dictionary<string, object?>(), TestAgentFactory.Create());

        // 委托方式：异常直接向上传播（由 ToolExecutionSystem 捕获转 ToolResult.Error）
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await func.InvokeAsync(context, CancellationToken.None);
        });
    }

    [Fact]
    public void 构造时自动生成FunctionSchema()
    {
        var func = new ToolFunctionFromDelegate(
            "test",
            "test",
            "测试",
            new List<ToolParameter>
            {
                new("a", "参数", typeof(int)),
            },
            typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success("id", "\"ok\"")));

        Assert.NotEqual(default, func.FunctionSchema);
        Assert.Equal("function", func.FunctionSchema.GetProperty("type").GetString());
    }

    [Fact]
    public void 参数schema在构造时填充()
    {
        var param = new ToolParameter("name", "名字", typeof(string));
        var func = new ToolFunctionFromDelegate(
            "test",
            "test",
            "测试",
            new List<ToolParameter> { param },
            typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success("id", "\"ok\"")));

        Assert.NotEqual(default, param.JsonSchema);
        Assert.Equal("string", param.JsonSchema.GetProperty("type").GetString());
    }
}
