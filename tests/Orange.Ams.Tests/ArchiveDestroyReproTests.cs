using Orange.Ams;
using Orange.Ams.Handles;
using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 复现「归档并销毁 AT 后归档区不显示」——根因：DestroyAgentTaskCore 里 StopAll 触发内核 AutoSave（fire-and-forget）
/// 与显式 Archive(ExternalRequest) 并发写 index.json（FileSystemArchiveStore 无并发保护）。
/// 修复：ArchiveSystem.Archive 加实例互斥锁串行化 + IsDestroyed 销毁守卫。
/// </summary>
public class ArchiveDestroyReproTests
{
    [Fact]
    public void 主Agent归档后_index含条目()
    {
        var agent = TestAgentFactory.Create();
        agent.IsMainAgent = true;
        agent.AgentTask = new AgentTask(agent); // 已在工厂注入，此处确保存在

        // 模拟 DestroyAgentTaskCore：StopAll -> Archive
        agent.AgentTask!.StopAll();
        var archiveId = agent.Archive!.ArchiveSystem!.Archive(agent, ArchiveReason.ExternalRequest);

        Assert.NotNull(archiveId);

        // 检查 index
        var index = TestAgentFactory.TestStore.LoadIndex();
        Assert.NotNull(index);
        Assert.Contains(index!.MainAgents, e => e.AgentId == agent.Id);
    }

    [Fact]
    public void 归档后销毁Agent_再归档已销毁Agent_被守卫跳过()
    {
        var agent = TestAgentFactory.Create();
        agent.IsMainAgent = true;
        agent.AgentTask = new AgentTask(agent);

        // 先保存 ArchiveSystem 引用（Destroy 后 agent.Archive 置 null）
        var archiveSystem = agent.Archive!.ArchiveSystem!;

        var archiveId = archiveSystem.Archive(agent, ArchiveReason.ExternalRequest);
        Assert.False(string.IsNullOrEmpty(archiveId));

        // 销毁后，AutoSave 迟到归档应被守卫跳过（返回空，不抛异常、不覆盖 index）
        agent.Destroy();
        var lateArchiveId = archiveSystem.Archive(agent, ArchiveReason.AutoSave);
        Assert.True(string.IsNullOrEmpty(lateArchiveId));
    }

    [Fact]
    public async Task 并发归档_锁串行化_不损坏index()
    {
        var agent = TestAgentFactory.Create();
        agent.IsMainAgent = true;
        agent.AgentTask = new AgentTask(agent);

        // 模拟 AutoSave（后台）与 ExternalRequest（前台）并发归档
        var tasks = new[]
        {
            Task.Run(() => agent.Archive!.ArchiveSystem!.Archive(agent, ArchiveReason.AutoSave)),
            Task.Run(() => agent.Archive!.ArchiveSystem!.Archive(agent, ArchiveReason.ExternalRequest)),
        };
        await Task.WhenAll(tasks);

        // index 必须有效且含条目（串行化后不损坏）
        var index = TestAgentFactory.TestStore.LoadIndex();
        Assert.NotNull(index);
        Assert.Contains(index!.MainAgents, e => e.AgentId == agent.Id);
    }
}
