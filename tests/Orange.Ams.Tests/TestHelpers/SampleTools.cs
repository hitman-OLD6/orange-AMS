using Orange.Ams.Tools;

namespace Orange.Ams.Tests.TestHelpers;

/// <summary>
/// 示例工具类——用于反射扫描和工具执行测试。
/// </summary>
[ToolPackage("test")]
public static class SampleTools
{
    [ToolFunction("计算两个整数的和")]
    public static int Add(
        [ToolParameter("第一个数")] int a,
        [ToolParameter("第二个数")] int b)
        => a + b;

    [ToolFunction("搜索文件")]
    public static async Task<string> SearchFileAsync(
        [ToolParameter("目录路径")] string path,
        [ToolParameter("搜索模式")] string pattern,
        [ToolParameter("是否递归")] bool recursive = false,
        CancellationToken ct = default)
    {
        await Task.Delay(10, ct);
        return $"找到文件: {pattern}";
    }

    [ToolFunction("获取字符串列表")]
    public static List<string> GetList(
        [ToolParameter("前缀")] string prefix)
        => new() { prefix + "1", prefix + "2" };

    [ToolFunction("总是抛出异常的工具")]
    public static string AlwaysThrow(
        [ToolParameter("忽略")] string input)
        => throw new InvalidOperationException("故意抛出异常");

    [ToolFunction("带自定义名称的工具", Name = "custom_name")]
    public static string CustomNamedTool(
        [ToolParameter("输入")] string input)
        => $"custom: {input}";

    [ToolFunction("获取 Agent 配置的工作区根路径")]
    public static object GetWorkspaceRoot(ToolCallContext context = null!)
        => new { workspaceRoot = context.Agent.Config!.WorkspaceRoot };

    [ToolFunction("返回错误结果")]
    public static object ReturnError(
        [ToolParameter("错误信息")] string message,
        ToolCallContext context = null!)
        => ToolResult.Error(context.ToolCallId, message);
}

/// <summary>测试用枚举。</summary>
public enum TestEnum { Red, Green, Blue }

/// <summary>
/// 含 [ToolFunction] 的实例类（用于测试实例方法扫描）。
/// </summary>
[ToolPackage("test")]
public class InstanceTools
{
    public string Prefix { get; }

    public InstanceTools(string prefix = "default")
    {
        Prefix = prefix;
    }

    [ToolFunction("拼接前缀和输入")]
    public string Concat(
        [ToolParameter("输入")] string input)
        => $"{Prefix}-{input}";
}

/// <summary>
/// 无 [ToolFunction] 的类（用于测试空扫描）。
/// </summary>
public class NoToolsClass
{
    public void DoSomething() { }
}

/// <summary>
/// 无无参构造的实例类（用于测试 ScanAssembly fail-fast）。
/// </summary>
[ToolPackage("test")]
public class NoParameterlessCtor
{
    public NoParameterlessCtor(int value) { }

    [ToolFunction("需要参数构造的工具")]
    public string DoWork([ToolParameter("输入")] string input)
        => input;
}

/// <summary>无 [ToolPackage] 的测试类（验证无包声明时的扫描行为）。</summary>
public static class NoPackageClass
{
    [ToolFunction("无包声明的测试工具")]
    public static string NoPackageTool([ToolParameter("输入")] string input)
        => input;
}
