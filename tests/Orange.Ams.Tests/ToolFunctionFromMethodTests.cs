using System.Reflection;

using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// ToolFunctionFromMethod 单元测试——验证反射方式创建工具函数。
/// </summary>
public class ToolFunctionFromMethodTests
{
    [Fact]
    public async Task 从静态方法创建_执行并返回结果()
    {
        var method = typeof(SampleTools).GetMethod(nameof(SampleTools.Add))!;
        var func = new ToolFunctionFromMethod(method);

        var args = new Dictionary<string, object?>
        {
            ["a"] = 3,
            ["b"] = 5,
        };
        var context = new ToolCallContext("call-1", args, TestAgentFactory.Create());

        var result = await func.InvokeAsync(context, CancellationToken.None);

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("8", result.ResultJson);
    }

    [Fact]
    public async Task 从实例方法创建_执行并返回结果()
    {
        var target = new InstanceTools("prefix");
        var method = typeof(InstanceTools).GetMethod(nameof(InstanceTools.Concat))!;
        var func = new ToolFunctionFromMethod(method, target);

        var args = new Dictionary<string, object?> { ["input"] = "hello" };
        var context = new ToolCallContext("call-2", args, TestAgentFactory.Create());

        var result = await func.InvokeAsync(context, CancellationToken.None);

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("prefix-hello", result.ResultJson);
    }

    [Fact]
    public void 方法名去Async后缀()
    {
        var method = typeof(SampleTools).GetMethod(nameof(SampleTools.SearchFileAsync))!;
        var func = new ToolFunctionFromMethod(method);

        Assert.Equal("test_SearchFile", func.Name);
    }

    [Fact]
    public void 特性Name覆盖方法名()
    {
        var method = typeof(SampleTools).GetMethod(nameof(SampleTools.CustomNamedTool))!;
        var func = new ToolFunctionFromMethod(method);

        Assert.Equal("test_custom_name", func.Name);
    }

    [Fact]
    public void 特性Description写入元数据()
    {
        var method = typeof(SampleTools).GetMethod(nameof(SampleTools.Add))!;
        var func = new ToolFunctionFromMethod(method);

        Assert.Equal("计算两个整数的和", func.Description);
    }

    [Fact]
    public void ToolParameter特性写入参数描述()
    {
        var method = typeof(SampleTools).GetMethod(nameof(SampleTools.Add))!;
        var func = new ToolFunctionFromMethod(method);

        Assert.Equal("第一个数", func.Parameters[0].Description);
        Assert.Equal("第二个数", func.Parameters[1].Description);
    }

    [Fact]
    public void 有默认值参数IsRequired为false()
    {
        var method = typeof(SampleTools).GetMethod(nameof(SampleTools.SearchFileAsync))!;
        var func = new ToolFunctionFromMethod(method);

        var recursiveParam = func.Parameters.First(p => p.Name == "recursive");
        Assert.False(recursiveParam.IsRequired);
    }

    [Fact]
    public void 无默认值参数IsRequired为true()
    {
        var method = typeof(SampleTools).GetMethod(nameof(SampleTools.SearchFileAsync))!;
        var func = new ToolFunctionFromMethod(method);

        var pathParam = func.Parameters.First(p => p.Name == "path");
        Assert.True(pathParam.IsRequired);
    }

    [Fact]
    public void CancellationToken参数被跳过()
    {
        var method = typeof(SampleTools).GetMethod(nameof(SampleTools.SearchFileAsync))!;
        var func = new ToolFunctionFromMethod(method);

        Assert.DoesNotContain(func.Parameters, p => p.Name == "ct");
        Assert.Equal(3, func.Parameters.Count); // path, pattern, recursive
    }

    [Fact]
    public async Task 异步方法Task返回值正确处理()
    {
        var method = typeof(SampleTools).GetMethod(nameof(SampleTools.SearchFileAsync))!;
        var func = new ToolFunctionFromMethod(method);

        var args = new Dictionary<string, object?>
        {
            ["path"] = "/tmp",
            ["pattern"] = "*.txt",
        };
        var context = new ToolCallContext("call-3", args, TestAgentFactory.Create());

        var result = await func.InvokeAsync(context, CancellationToken.None);

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("*.txt", result.ResultJson);
    }

    [Fact]
    public async Task 参数类型转换_字符串转整数()
    {
        var method = typeof(SampleTools).GetMethod(nameof(SampleTools.Add))!;
        var func = new ToolFunctionFromMethod(method);

        var args = new Dictionary<string, object?>
        {
            ["a"] = "42",
            ["b"] = "8",
        };
        var context = new ToolCallContext("call-4", args, TestAgentFactory.Create());

        var result = await func.InvokeAsync(context, CancellationToken.None);

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("50", result.ResultJson);
    }
}
