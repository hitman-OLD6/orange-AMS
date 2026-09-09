using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 委托机制基础设施测试（阶段 3）——AgentRegistry + Agent.Destroy + DelegationModule + ReportModule。
/// </summary>
public class DelegationInfrastructureTests : IDisposable
{
    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    [Fact]
    public void AgentRegistry_RegisterAndGet()
    {
        var agent = TestAgentFactory.Create();

        var found = AgentRegistry.Get(agent.Id);
        Assert.NotNull(found);
        Assert.Same(agent, found);
    }

    [Fact]
    public void AgentRegistry_Unregister()
    {
        var agent = TestAgentFactory.Create();
        var id = agent.Id;

        agent.Destroy();

        Assert.Null(AgentRegistry.Get(id));
    }

    [Fact]
    public void AgentRegistry_DuplicateId_Throws()
    {
        // Agent 构造时自动注册，正常场景不会冲突。
        // 手动注册同一 Agent 会因 ConcurrentDictionary.TryAdd 失败而抛异常。
        var agent = TestAgentFactory.Create();
        Assert.Throws<InvalidOperationException>(() => AgentRegistry.Register(agent));
    }

    [Fact]
    public void Agent_Destroy_ClearsModules()
    {
        var agent = TestAgentFactory.Create();
        agent.Destroy();

        Assert.Null(agent.GetModule<ConfigModule>());
        Assert.Null(agent.Config);
        Assert.Null(agent.Role);
        Assert.Null(agent.Conversation);
        Assert.Null(agent.AgentFlow);
    }

    [Fact]
    public void Agent_Destroy_Idempotent()
    {
        var agent = TestAgentFactory.Create();

        agent.Destroy();
        agent.Destroy(); // 不抛异常

        Assert.Null(agent.Config);
    }

    [Fact]
    public void Agent_Destroy_ThrowsOnUse()
    {
        var agent = TestAgentFactory.Create();
        // 先捕获引用——Destroy 后 agent.AgentFlow 属性变 null，但模块对象仍存在
        var flow = agent.AgentFlow;
        Assert.NotNull(flow);
        agent.Destroy();

        Assert.Throws<ObjectDisposedException>(() => flow!.SubmitUserInput("test"));
    }

    [Fact]
    public void DelegationModule_ParentAgentId()
    {
        var parentAgent = TestAgentFactory.Create();
        var linkedCts = new CancellationTokenSource();
        var module = new DelegationModule("test-del", "TestDelegation", "委托内容", linkedCts, parentAgent.Id);

        Assert.Equal(parentAgent.Id, module.ParentAgentId);
        Assert.Equal("委托内容", module.FormattedDelegation);
        Assert.Same(linkedCts, module.LinkedCts);

        linkedCts.Dispose();
    }

    [Fact]
    public void DelegationModule_OnDestroy_DisposesLinkedCts()
    {
        var parentAgent = TestAgentFactory.Create();
        var linkedCts = new CancellationTokenSource();
        var module = new DelegationModule("test-del", "TestDelegation", "委托内容", linkedCts, parentAgent.Id);
        module.Register(parentAgent);

        parentAgent.Destroy();

        // CTS 被 Dispose 后，IsCancellationRequested 仍可读但 Token.IsCancellationRequested 不会抛
        // 验证 CTS 已释放：尝试 Cancel 应抛 ObjectDisposedException
        Assert.Throws<ObjectDisposedException>(() => linkedCts.Cancel());
    }
}
