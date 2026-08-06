using Orange.Ams;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>跟随模式决策逻辑（FollowTargetResolver）规则测试。</summary>
public sealed class FollowTargetResolverTests : IDisposable
{
    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    private static Agent CreateAgent() => TestAgentFactory.Create();

    /// <summary>在 parent 上注册子 agent 型委托后端（ChildAgentId 指向 child）。</summary>
    private static SubAgentBackendModule RegisterDelegation(Agent parent, Agent child, string delegationId)
    {
        var backend = new SubAgentBackendModule(delegationId, "CodeAnalysis", "CodeAnalyzerRole")
        {
            ChildAgentId = child.Id,
        };
        parent.RegisterBackendModule(backend);
        return backend;
    }

    [Fact]
    public void DiveDeepest_链式委托_下钻到叶子()
    {
        var m = CreateAgent();
        var a = CreateAgent();
        var a1 = CreateAgent();
        RegisterDelegation(m, a, "del-m-a");
        RegisterDelegation(a, a1, "del-a-a1");

        Assert.Equal(a1, FollowTargetResolver.DiveDeepest(m));
    }

    [Fact]
    public void DiveDeepest_无活跃委托_返回根()
    {
        var m = CreateAgent();

        Assert.Equal(m, FollowTargetResolver.DiveDeepest(m));
    }

    [Fact]
    public void GetFirstActiveChild_并行委托_按发起顺序返回第一个()
    {
        var m = CreateAgent();
        var a = CreateAgent();
        var b = CreateAgent();
        RegisterDelegation(m, a, "del-1");
        RegisterDelegation(m, b, "del-2");

        Assert.Equal(a, FollowTargetResolver.GetFirstActiveChild(m));
    }

    [Fact]
    public void GetFirstActiveChild_已汇报_跳过()
    {
        var m = CreateAgent();
        var a = CreateAgent();
        var b = CreateAgent();
        var backendA = RegisterDelegation(m, a, "del-1");
        RegisterDelegation(m, b, "del-2");
        backendA.WriteReport("Success", """{"result":"ok"}"""); // a 已汇报 → 不活跃

        Assert.Equal(b, FollowTargetResolver.GetFirstActiveChild(m));
    }

    [Fact]
    public void GetFirstActiveChild_子agent已销毁_跳过()
    {
        var m = CreateAgent();
        var a = CreateAgent();
        var b = CreateAgent();
        RegisterDelegation(m, a, "del-1");
        RegisterDelegation(m, b, "del-2");
        a.Destroy(); // 子 agent 已销毁 → 跳过

        Assert.Equal(b, FollowTargetResolver.GetFirstActiveChild(m));
    }

    [Fact]
    public void ResolveAfterReport_唯一活跃子_上浮到父()
    {
        var m = CreateAgent();
        var a = CreateAgent();
        var backendA = RegisterDelegation(m, a, "del-1");
        backendA.WriteReport("Success", """{"result":"ok"}""");

        Assert.Equal(m, FollowTargetResolver.ResolveAfterReport(m, a.Id));
    }

    [Fact]
    public void ResolveAfterReport_有兄弟活跃_平移到兄弟()
    {
        var m = CreateAgent();
        var a = CreateAgent();
        var b = CreateAgent();
        var backendA = RegisterDelegation(m, a, "del-1");
        RegisterDelegation(m, b, "del-2");
        backendA.WriteReport("Success", """{"result":"ok"}"""); // A 刚汇报

        Assert.Equal(b, FollowTargetResolver.ResolveAfterReport(m, a.Id));
    }

    [Fact]
    public void ResolveAfterReport_重选目标有活跃委托_继续下钻()
    {
        var m = CreateAgent();
        var a = CreateAgent();
        var b = CreateAgent();
        var b1 = CreateAgent();
        var backendA = RegisterDelegation(m, a, "del-1");
        RegisterDelegation(m, b, "del-2");
        backendA.WriteReport("Success", """{"result":"ok"}"""); // A 已汇报
        RegisterDelegation(b, b1, "del-b-b1"); // B 名下活跃委托 → 应继续下钻到 B1

        Assert.Equal(b1, FollowTargetResolver.ResolveAfterReport(m, a.Id));
    }

    [Fact]
    public void ResolveAfterReport_无其他活跃子_停在父()
    {
        var m = CreateAgent();
        var a = CreateAgent();
        var backendA = RegisterDelegation(m, a, "del-1");
        backendA.WriteReport("Success", """{"result":"ok"}""");
        // 父下无其他活跃子 agent，目标 = 父；父自身也无活跃委托 → 停在父
        Assert.Equal(m, FollowTargetResolver.ResolveAfterReport(m, a.Id));
    }
}
