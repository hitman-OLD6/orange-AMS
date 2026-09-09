using Orange.Ams.AiService;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 思考截断续写 + max_tokens 覆盖链 + 降级报错测试（R6/R7/R8）。
/// </summary>
public class ThinkingTruncationTests
{
    // R7：覆盖链起点——AiRequestOptions.Default.MaxTokens 应为 null（跟随覆盖链，由 AI 服务 client 或全局默认决定）
    [Fact]
    public void AiRequestOptions_Default_MaxTokens为Null()
    {
        Assert.Null(AiRequestOptions.Default.MaxTokens);
    }

    // IQ1：AiResponse 携带 FinishReason（供上层检测[思考截断]）
    [Fact]
    public void AiResponse_携带FinishReason()
    {
        var resp = new AiResponse(null, "思考内容", null, null, "length");

        Assert.Equal("length", resp.FinishReason);
        Assert.Equal("思考内容", resp.ThinkingContent);
    }

    // R8/IQ6：FailActive 活跃时写 Failure 汇报 + 完成 ReportTcs
    [Fact]
    public async Task FailActive_活跃时_写Failure并完成ReportTcs()
    {
        var backend = new InternalDelegationBackendModule("del-1", "SomeType", "TargetRole");
        backend.OriginRoleId = "OriginRole";
        backend.IsActive = true;

        backend.FailActive("测试失败原因");

        Assert.False(backend.IsActive);
        Assert.True(backend.HasReport);
        Assert.Equal("Failure", backend.ReportTypeId);
        var report = await backend.ReportTcs.Task;
        Assert.Equal("Failure", report.ReportTypeId);
    }

    // R8/IQ6：FailActive 幂等——已汇报后不重复收尾
    [Fact]
    public void FailActive_已汇报_幂等跳过()
    {
        var backend = new InternalDelegationBackendModule("del-1", "SomeType", "TargetRole");
        backend.IsActive = true;
        backend.WriteReport("Success", """{"r":"ok"}""");

        backend.FailActive("不应覆盖");

        Assert.Equal("Success", backend.ReportTypeId);
        Assert.False(backend.ReportTcs.Task.IsCompleted);
    }

    // R8/IQ6：FailActive 非活跃时跳过
    [Fact]
    public void FailActive_非活跃_跳过()
    {
        var backend = new InternalDelegationBackendModule("del-1", "SomeType", "TargetRole");
        backend.IsActive = false;

        backend.FailActive("不应处理");

        Assert.False(backend.HasReport);
        Assert.False(backend.ReportTcs.Task.IsCompleted);
    }
}
