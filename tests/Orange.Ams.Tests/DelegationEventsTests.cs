using Orange.Ams;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>内核委托生命周期事件（DelegationEvents）触发测试。</summary>
public sealed class DelegationEventsTests : IDisposable
{
    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    private static SubAgentBackendModule RegisterSubBackend(Agent parent, Agent child, string delegationId)
    {
        var backend = new SubAgentBackendModule(delegationId, "CodeAnalysis", "CodeAnalyzerRole")
        {
            ChildAgentId = child.Id,
        };
        parent.RegisterBackendModule(backend);
        return backend;
    }

    [Fact]
    public void WriteReport_子agent型后端_触发ReportSubmitted_参数为父子和agentId()
    {
        var parent = TestAgentFactory.Create();
        var childAgent = TestAgentFactory.Create();
        var backend = RegisterSubBackend(parent, childAgent, "del-1");

        (Guid ParentId, Guid ChildId)? raised = null;
        Action<Guid, Guid> handler = (p, c) => raised = (p, c);
        DelegationEvents.ReportSubmitted += handler;
        try
        {
            backend.WriteReport("Success", """{"result":"ok"}""");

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
    public void WriteReport_无ChildAgentId_不触发ReportSubmitted()
    {
        var parent = TestAgentFactory.Create();
        var backend = new SubAgentBackendModule("del-2", "CodeAnalysis", "CodeAnalyzerRole");
        parent.RegisterBackendModule(backend); // ChildAgentId 保持 Guid.Empty

        var raised = 0;
        Action<Guid, Guid> handler = (_, _) => raised++;
        DelegationEvents.ReportSubmitted += handler;
        try
        {
            backend.WriteReport("Failure", """{"error":"x"}""");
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
        var backend = RegisterSubBackend(parent, childAgent, "del-3");

        var raised = 0;
        Action<Guid, Guid> handler = (_, _) => raised++;
        DelegationEvents.ReportSubmitted += handler;
        try
        {
            backend.WriteReport("Failure", """{"error":"boom"}""");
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
        // GrillBackendModule 继承 DelegationBackendModule 但非 GrillCapableBackendModule（无子 agent）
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
