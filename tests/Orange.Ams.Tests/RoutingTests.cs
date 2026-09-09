using Orange.Ams.AiService;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 简化模型路由单元测试——验证关键词路由、独占、接管、30 分钟惰性释放、同分 tie-break。
/// </summary>
public class RoutingTests
{
    private class TestClient : IAiServiceClient
    {
        public string ProviderName => "test";
        public void Initialize(System.Text.Json.JsonElement config, string apiKey) { }
        public Task<AiResponse> SendAsync(AiRequest request, CancellationToken ct)
            => Task.FromResult(new AiResponse("test", null, null, null));
    }

    private static AiServiceManager CreateManager(params (string Id, double Q, double C)[] services)
    {
        var m = new AiServiceManager();
        foreach (var (id, q, c) in services)
            m.Register(id, new TestClient(), q, c);
        return m;
    }

    private static string? Acquire(AiServiceManager m, RoutingKeyword kw, bool cp = false)
    {
        var t = m.AcquireToken("role", "agent", kw, cp);
        return t is null ? null : m.GetServiceByToken(t.Value)?.ServiceId;
    }

    // ═══════════════ 四关键词选择 ═══════════════

    [Fact]
    public void Max_选择质量最高服务()
    {
        var m = CreateManager(("low", 5, 2), ("mid", 8, 5), ("high", 10, 8));
        Assert.Equal("high", Acquire(m, RoutingKeyword.Max));
    }

    [Fact]
    public void HighQuality_选择池内质量最高()
    {
        var m = CreateManager(("low", 5, 2), ("high", 10, 8));
        Assert.Equal("high", Acquire(m, RoutingKeyword.HighQuality));
    }

    [Fact]
    public void Value_选择性价比最高()
    {
        // quality-cost: a=8-2=6, b=9-8=1, c=6-1=5 -> a 最大
        var m = CreateManager(("a", 8, 2), ("b", 9, 8), ("c", 6, 1));
        Assert.Equal("a", Acquire(m, RoutingKeyword.Value));
    }

    [Fact]
    public void Cheapest_选择成本最低()
    {
        var m = CreateManager(("a", 8, 2), ("b", 9, 8), ("c", 6, 1));
        Assert.Equal("c", Acquire(m, RoutingKeyword.Cheapest));
    }

    [Fact]
    public void 同分_按注册顺序取首个()
    {
        var m = CreateManager(("a", 8, 2), ("b", 8, 2));
        Assert.Equal("a", Acquire(m, RoutingKeyword.Value));
    }

    // ═══════════════ 独占 / 非独占 ═══════════════

    [Fact]
    public void 独占_服务从可用池移除()
    {
        var m = CreateManager(("a", 8, 2), ("b", 6, 1));
        var t = m.AcquireToken("role", "agent", RoutingKeyword.HighQuality, cachePreferring: true);
        Assert.NotNull(t);
        Assert.DoesNotContain(m.GetAvailableServices(), s => s.ServiceId == "a");
        Assert.Contains(m.GetAvailableServices(), s => s.ServiceId == "b");
    }

    [Fact]
    public void 非独占_服务留在池中()
    {
        var m = CreateManager(("a", 8, 2), ("b", 6, 1));
        var t = m.AcquireToken("role", "agent", RoutingKeyword.HighQuality, cachePreferring: false);
        Assert.NotNull(t);
        Assert.Contains(m.GetAvailableServices(), s => s.ServiceId == "a");
    }

    [Fact]
    public void RemoveToken_独占服务回池()
    {
        var m = CreateManager(("a", 8, 2), ("b", 6, 1));
        var t = m.AcquireToken("role", "agent", RoutingKeyword.HighQuality, cachePreferring: true)!;
        Assert.DoesNotContain(m.GetAvailableServices(), s => s.ServiceId == "a");
        m.RemoveToken(t.Value);
        Assert.Contains(m.GetAvailableServices(), s => s.ServiceId == "a");
    }

    // ═══════════════ token 复用 / 接管 ═══════════════

    [Fact]
    public void 复用Token_返回同一服务()
    {
        var m = CreateManager(("a", 8, 2), ("b", 6, 1));
        var t = m.AcquireToken("role", "agent", RoutingKeyword.HighQuality, false)!;
        Assert.Equal("a", m.GetServiceByToken(t.Value)!.ServiceId);
        Assert.Equal("a", m.GetServiceByToken(t.Value)!.ServiceId);
    }

    [Fact]
    public void 非最强_优先无缓存_全有缓存才接管()
    {
        var m = CreateManager(("a", 8, 2), ("b", 6, 1));
        // role1 申请 a（非独占，a 有缓存）
        var t1 = m.AcquireToken("role1", "agent1", RoutingKeyword.HighQuality, false)!;
        Assert.Equal("a", m.GetServiceByToken(t1.Value)!.ServiceId);
        // role2 优先无缓存 -> 选 b
        var t2 = m.AcquireToken("role2", "agent2", RoutingKeyword.HighQuality, false)!;
        Assert.Equal("b", m.GetServiceByToken(t2.Value)!.ServiceId);
        // 现在 a、b 都有缓存。role3 全有缓存 -> 选质量最高 a，接管 t1
        var t3 = m.AcquireToken("role3", "agent3", RoutingKeyword.HighQuality, false)!;
        Assert.Equal("a", m.GetServiceByToken(t3.Value)!.ServiceId);
        Assert.Null(m.GetServiceByToken(t1.Value)); // t1 被接管
    }

    [Fact]
    public void Max_跨独占边界接管()
    {
        var m = CreateManager(("a", 10, 5), ("b", 6, 1));
        // role1 独占 a
        var t1 = m.AcquireToken("role1", "agent1", RoutingKeyword.HighQuality, cachePreferring: true)!;
        Assert.Equal("a", m.GetServiceByToken(t1.Value)!.ServiceId);
        Assert.DoesNotContain(m.GetAvailableServices(), s => s.ServiceId == "a");
        // role2 Max（强制缓存优先=false）跨边界选全局最高 a，接管 t1
        var t2 = m.AcquireToken("role2", "agent2", RoutingKeyword.Max, false)!;
        Assert.Equal("a", m.GetServiceByToken(t2.Value)!.ServiceId);
        Assert.Null(m.GetServiceByToken(t1.Value));
    }

    [Fact]
    public void HighQuality_池内全低于5_等效最强跨边界()
    {
        var m = CreateManager(("a", 9, 5), ("b", 4, 1), ("c", 3, 1));
        // role1 独占 a（HighQuality + 缓存优先 true）
        var t1 = m.AcquireToken("role1", "agent1", RoutingKeyword.HighQuality, cachePreferring: true)!;
        Assert.Equal("a", m.GetServiceByToken(t1.Value)!.ServiceId);
        Assert.DoesNotContain(m.GetAvailableServices(), s => s.ServiceId == "a");
        // 池内剩 b(4) c(3)，全 <5 -> role2 HighQuality 等效最强，跨边界选 a 接管 t1
        var t2 = m.AcquireToken("role2", "agent2", RoutingKeyword.HighQuality, false)!;
        Assert.Equal("a", m.GetServiceByToken(t2.Value)!.ServiceId);
        Assert.Null(m.GetServiceByToken(t1.Value));
    }

    // ═══════════════ 30 分钟惰性释放 ═══════════════

    [Fact]
    public void 过期映射_下次申请时释放()
    {
        var m = CreateManager(("a", 8, 2), ("b", 6, 1));
        var t0 = DateTimeOffset.UtcNow;
        m.Clock = () => t0;
        var t1 = m.AcquireToken("role1", "agent1", RoutingKeyword.HighQuality, false)!;
        Assert.Equal("a", m.GetServiceByToken(t1.Value)!.ServiceId);

        // 31 分钟后，触发惰性释放：t1 过期，a 变无缓存
        m.Clock = () => t0.AddMinutes(31);
        var t2 = m.AcquireToken("role2", "agent2", RoutingKeyword.HighQuality, false)!;
        Assert.Equal("a", m.GetServiceByToken(t2.Value)!.ServiceId);
        Assert.Null(m.GetServiceByToken(t1.Value)); // t1 已释放
    }

    [Fact]
    public void 滑动窗口_请求重置计时()
    {
        var m = CreateManager(("a", 8, 2), ("b", 6, 1));
        var t0 = DateTimeOffset.UtcNow;
        m.Clock = () => t0;
        var t1 = m.AcquireToken("role1", "agent1", RoutingKeyword.HighQuality, false)!;

        // 25 分钟后 TouchToken（未满 30 分钟）
        m.Clock = () => t0.AddMinutes(25);
        m.TouchToken(t1.Value);

        // 再过 25 分钟（距上次 Touch 25 分钟 < 30），不应释放
        m.Clock = () => t0.AddMinutes(50);
        Assert.Equal("a", m.GetServiceByToken(t1.Value)!.ServiceId);

        // 再触发 Acquire 也不会释放 t1（距今 < 30）
        var t2 = m.AcquireToken("role2", "agent2", RoutingKeyword.HighQuality, false)!;
        Assert.Equal("b", m.GetServiceByToken(t2.Value)!.ServiceId);
        Assert.NotNull(m.GetServiceByToken(t1.Value));
    }
}
