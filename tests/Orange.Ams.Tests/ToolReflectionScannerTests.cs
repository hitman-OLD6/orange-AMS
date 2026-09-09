using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// ToolReflectionScanner 单元测试——验证反射扫描。
/// </summary>
public class ToolReflectionScannerTests
{
    [Fact]
    public void ScanType_扫描静态方法并注册()
    {
        var registry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(registry.Register);

        scanner.ScanType(typeof(SampleTools));

        Assert.NotNull(registry.Get("test_Add"));
        Assert.NotNull(registry.Get("test_SearchFile"));
        Assert.NotNull(registry.Get("test_GetList"));
        Assert.NotNull(registry.Get("test_AlwaysThrow"));
        Assert.NotNull(registry.Get("test_custom_name"));
    }

    [Fact]
    public void ScanObject_扫描实例方法并注册()
    {
        var registry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(registry.Register);

        scanner.ScanObject(new InstanceTools("test"));

        Assert.NotNull(registry.Get("test_Concat"));
    }

    [Fact]
    public void ScanAssembly_扫描程序集所有工具类()
    {
        var registry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(registry.Register);

        // 程序集中含 NoParameterlessCtor（无无参构造），ScanAssembly 会抛异常（决策 85）
        // 验证异常消息指向正确的类型
        var ex = Assert.Throws<InvalidOperationException>(
            () => scanner.ScanAssembly(typeof(SampleTools).Assembly));
        Assert.Contains("NoParameterlessCtor", ex.Message);
    }

    [Fact]
    public void ScanType_无工具方法的类型不注册任何工具()
    {
        var registry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(registry.Register);

        scanner.ScanType(typeof(NoToolsClass));

        Assert.Empty(registry.GetAll());
    }

    [Fact]
    public void ScanType_无无参构造的类不实例化不抛异常()
    {
        var registry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(registry.Register);

        // ScanType 不做实例化校验（决策 85 只在 ScanAssembly 中校验）
        // NoParameterlessCtor 含 [ToolFunction] 方法，ScanType 应正常注册
        scanner.ScanType(typeof(NoParameterlessCtor));

        Assert.NotNull(registry.Get("test_DoWork"));
    }
}
