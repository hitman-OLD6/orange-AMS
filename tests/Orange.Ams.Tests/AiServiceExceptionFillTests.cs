using Orange.Ams.AiService;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// AiServiceException.ServiceId 补填测试（实现 S5）——验证 Message 动态拼接与 FillServiceId 行为。
/// </summary>
public class AiServiceExceptionFillTests
{
    [Fact]
    public void 构造_带ServiceId_Message含服务标识()
    {
        var ex = new AiServiceException("svc-1", "测试错误", null, AiErrorCategory.ServiceUnavailable);

        Assert.Equal("svc-1", ex.ServiceId);
        Assert.Contains("svc-1", ex.Message);
        Assert.Contains("测试错误", ex.Message);
    }

    [Fact]
    public void 构造_ServiceId为空_Message显示空占位()
    {
        var ex = new AiServiceException("", "测试错误", null, AiErrorCategory.ServiceUnavailable);

        Assert.Equal("", ex.ServiceId);
        Assert.Contains("服务 []", ex.Message);
        Assert.Contains("测试错误", ex.Message);
    }

    [Fact]
    public void FillServiceId_为空时补填_Message同步更新()
    {
        var ex = new AiServiceException("", "测试错误", null, AiErrorCategory.ServiceUnavailable);

        ex.FillServiceId("svc-1");

        Assert.Equal("svc-1", ex.ServiceId);
        // Message 动态拼接：补填后不再显示"服务 []"
        Assert.DoesNotContain("服务 []", ex.Message);
        Assert.Contains("服务 [svc-1]", ex.Message);
    }

    [Fact]
    public void FillServiceId_已有ServiceId不覆盖()
    {
        var ex = new AiServiceException("svc-original", "测试错误", null, AiErrorCategory.ServiceUnavailable);

        ex.FillServiceId("svc-new");

        Assert.Equal("svc-original", ex.ServiceId);
        Assert.Contains("服务 [svc-original]", ex.Message);
    }
}
