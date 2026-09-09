using Orange.Ams;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>内核委托生命周期事件（DelegationEvents）触发测试（服务化后汇报权威在子 agent DelegationModule）。</summary>
public sealed class DelegationEventsTests : IDisposable
{
    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    /// <summary>注册子 agent 的委托模块（ParentAgentId 指向 parent）。</summary>
    private static DelegationModule RegisterSubDelegation(Agent child, Guid parentId, string delegationId)
    {
        var module = new DelegationModule(delegationId, "CodeAnalysis", "formatted", new CancellationTokenSource(), parentId);
        module.Register(child);
        return module;
    }

    [Fact]
    public void WriteReport_子agent型委托_触发ReportSubmitted_参数为父子和agentId()
    {
        var parent = TestAgentFactory.Create();
        var childAgent = TestAgentFactory.Create();
        var module = RegisterSubDelegation(childAgent, parent.Id, "del-1");

        (Guid ParentId, Guid ChildId)? raised = null;
        Action<Guid, Guid> handler = (p, c) => raised = (p, c);
        DelegationEvents.ReportSubmitted += handler;
        try
        {
            module.WriteReport("Success", """{"result":"ok"}""");

            Assert.NotNull(raised);
            Assert.Equal(parent.Id, raised.Value.ParentId);
            Assert.Equal(childAgent.Id, raised.Value.ChildId);
        }
        finally
        {
            DelegationEvents.ReportSubmitted -= handler;
        }
    }

    [Fact]
    public void WriteReport_无ParentAgentId_不触发ReportSubmitted()
    {
        var childAgent = TestAgentFactory.Create();
        var module = RegisterSubDelegation(childAgent, Guid.Empty, "del-2");

        var raised = 0;
        Action<Guid, Guid> handler = (_, _) => raised++;
        DelegationEvents.ReportSubmitted += handler;
        try
        {
            module.WriteReport("Failure", """{"error":"x"}""");
            Assert.Equal(0, raised);
        }
        finally
        {
            DelegationEvents.ReportSubmitted -= handler;
        }
    }

    [Fact]
    public void WriteReport_失败汇报_同样触发ReportSubmitted()
    {
        var parent = TestAgentFactory.Create();
        var childAgent = TestAgentFactory.Create();
        var module = RegisterSubDelegation(childAgent, parent.Id, "del-3");

        var raised = 0;
        Action<Guid, Guid> handler = (_, _) => raised++;
        DelegationEvents.ReportSubmitted += handler;
        try
        {
            module.WriteReport("Failure", """{"error":"boom"}""");
            Assert.Equal(1, raised);
        }
        finally
        {
            DelegationEvents.ReportSubmitted -= handler;
        }
    }

    [Fact]
    public void WriteReport_非子agent型后端_不触发ReportSubmitted()
    {
        var parent = TestAgentFactory.Create();
        // GrillBackendModule 继承 DelegationBackendModule 但无子 agent（模块类后端，保持模块形态）
        var backend = new GrillBackendModule(Guid.NewGuid().ToString("N"), "GrillBackend");
        parent.RegisterBackendModule(backend);

        var raised = 0;
        Action<Guid, Guid> handler = (_, _) => raised++;
        DelegationEvents.ReportSubmitted += handler;
        try
        {
            backend.WriteReport("Accepted", """{"result":"ok"}""");
            Assert.Equal(0, raised);
        }
        finally
        {
            DelegationEvents.ReportSubmitted -= handler;
        }
    }
}
