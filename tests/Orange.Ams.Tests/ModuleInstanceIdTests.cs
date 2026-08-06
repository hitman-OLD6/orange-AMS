using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 模块实例标识（Module Instance Id）测试——验证格式、稳定性、多实例区分与存档/读档保留。
/// </summary>
public class ModuleInstanceIdTests : IDisposable
{
    public void Dispose() => AgentRegistry.Clear();

    [Fact]
    public void InstanceId_格式为_agentId_模块类型_guid8()
    {
        var agent = TestAgentFactory.Create();
        var conversation = agent.Conversation!;

        var id = conversation.InstanceId;

        var expectedPrefix = $"{agent.Id:N}/{conversation.ModuleTypeId}/";
        Assert.StartsWith(expectedPrefix, id);

        // 末尾 8 位 hex
        var suffix = id[(expectedPrefix.Length)..];
        Assert.Equal(8, suffix.Length);
        Assert.All(suffix, c => Assert.True((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')));
    }

    [Fact]
    public void InstanceId_同实例多次访问_稳定不变()
    {
        var agent = TestAgentFactory.Create();
        var conversation = agent.Conversation!;

        var first = conversation.InstanceId;
        var second = conversation.InstanceId;

        Assert.Equal(first, second);
    }

    [Fact]
    public void InstanceId_同类型多实例_互不相同()
    {
        var agent = TestAgentFactory.Create();

        var report1 = new SubAgentBackendModule("id1", "CodeAnalysis", "CodeAnalyzerRole", null, null);
        agent.RegisterBackendModule(report1);

        var report2 = new SubAgentBackendModule("id2", "CodeAnalysis", "CodeAnalyzerRole", null, null);
        agent.RegisterBackendModule(report2);

        Assert.NotEqual(report1.InstanceId, report2.InstanceId);
        // 均以 agentId/SubAgentBackendModule/ 开头
        var prefix = $"{agent.Id:N}/SubAgentBackendModule/";
        Assert.StartsWith(prefix, report1.InstanceId);
        Assert.StartsWith(prefix, report2.InstanceId);
    }

    [Fact]
    public void InstanceId_未注册时访问_抛异常()
    {
        var module = new SubAgentBackendModule("id", "CodeAnalysis", "CodeAnalyzerRole", null, null);

#pragma warning disable CS0612
        Assert.Throws<InvalidOperationException>(() => module.InstanceId);
#pragma warning restore CS0612
    }

    [Fact]
    public void InstanceId_存档读档_保留原标识()
    {
        var agent = TestAgentFactory.Create();
        var conversation = agent.Conversation!;

        // 触发惰性生成，捕获存档前的标识
        var idBeforeArchive = conversation.InstanceId;

        // 归档
        var store = TestAgentFactory.TestStore;
        var archiveId = agent.Archive!.ArchiveSystem!.Archive(agent, ArchiveReason.RuntimeInterrupted);

        // 读档——先清注册表避免 Id 冲突
        AgentRegistry.Clear();
        var loaded = Systems.ArchiveSystem.BuildAgentFromArchive(
            store, store.Load(archiveId)!, toolSourceAgent: agent);

        // 读档后实例标识应从存档恢复，与存档前一致（非重生成）
        Assert.Equal(idBeforeArchive, loaded.Conversation!.InstanceId);
    }
}
