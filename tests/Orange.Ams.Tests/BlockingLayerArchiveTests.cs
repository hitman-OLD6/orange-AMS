using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 阻塞执行表归档测试（ADR 0027）——验证 GetLayerSnapshots + AgentFlowModule 归档/读档 blockingLayers。
/// </summary>
public class BlockingLayerArchiveTests : IDisposable
{
    public void Dispose() => AgentRegistry.Clear();

    private static ToolCallHandle CreateHandle(string toolCallId)
    {
        var entry = new ParseResultEntry("build-1");
        return new ToolCallHandle(toolCallId, "func", "{}", entry, CancellationToken.None, TimeSpan.FromSeconds(60));
    }

    [Fact]
    public void GetLayerSnapshots_仅返回有pendingHandle的layer()
    {
        var registry = new ToolRegistryModule();

        // layer1: 有 pending handle
        string layer1 = registry.AllocateLayer();
        registry.RegisterToolCall(layer1, CreateHandle("tc-1"));

        // layer2: 全部完成
        string layer2 = registry.AllocateLayer();
        var h2 = CreateHandle("tc-2");
        h2.Phase = ToolCallPhase.Completed; // 模拟 Handle 完成
        registry.RegisterToolCall(layer2, h2);
        registry.IncrementCompleted(layer2);

        // layer3: 异步 layer 有 pending
        string layer3 = registry.AllocateLayer();
        registry.RegisterToolCall(layer3, CreateHandle("tc-3"));
        registry.GetLayerState(layer3)!.IsAsync = true;

        var snapshots = registry.GetLayerSnapshots();

        // layer2 已完成不入表；layer1 和 layer3 入表
        Assert.Equal(2, snapshots.Count);
        Assert.Contains(snapshots, s => s.LayerId == layer1 && !s.IsAsync && s.PendingToolCallIds.Contains("tc-1"));
        Assert.Contains(snapshots, s => s.LayerId == layer3 && s.IsAsync && s.PendingToolCallIds.Contains("tc-3"));
    }

    [Fact]
    public void GetLayerSnapshots_无pending返回空()
    {
        var registry = new ToolRegistryModule();
        string layerId = registry.AllocateLayer();
        var handle = CreateHandle("tc-1");
        handle.Phase = ToolCallPhase.Completed; // 模拟 Handle 完成
        registry.RegisterToolCall(layerId, handle);
        registry.IncrementCompleted(layerId);

        var snapshots = registry.GetLayerSnapshots();
        Assert.Empty(snapshots);
    }

    [Fact]
    public void AgentFlowModule_归档读档_blockingLayers回填()
    {
        var store = TestAgentFactory.TestStore;
        var registry = new ToolRegistryModule();
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);

        // 构造一个 pending layer
        string layerId = registry.AllocateLayer();
        registry.RegisterToolCall(layerId, CreateHandle("tc-1"));

        // 归档
        var archiveSystem = agent.Archive!.ArchiveSystem!;
        var archiveId = archiveSystem.Archive(agent, ArchiveReason.RuntimeInterrupted);

        // 读档（BuildAgentFromArchive 末尾调 RestoreFlowState——重试 pending 工具）——先清注册表避免 Id 冲突
        AgentRegistry.Clear();
        // 用顶层入口读档，工具由原 agent 注入
        var loaded = Systems.ArchiveSystem.BuildAgentFromArchive(store, store.Load(archiveId)!, toolSourceAgent: agent);

        // 验证 ArchivedBlockingLayers 已回填
        var archived = loaded.AgentFlow!.ArchivedBlockingLayers;
        Assert.Single(archived);
        Assert.Equal(layerId, archived[0].LayerId);
        Assert.False(archived[0].IsAsync);
        Assert.Contains("tc-1", archived[0].PendingToolCallIds);
    }

    [Fact]
    public void DelegationBackendModule_LayerId归档读档()
    {
        var parentAgent = TestAgentFactory.Create();
        var childAgentId = Guid.NewGuid();
        var reportModule = new SubAgentBackendModule("test-id", "CodeAnalysis", "CodeAnalyzerRole", null, null);
        reportModule.ChildAgentId = childAgentId; // 设置 ChildAgentId 以便读档后匹配
        reportModule.LayerId = "parent-layer-1";  // 设置 LayerId 以验证归档读档保留
        parentAgent.RegisterBackendModule(reportModule);
        parentAgent.ContextManager!.RegisterContributor(reportModule);

        var archiveSystem = parentAgent.Archive!.ArchiveSystem!;
        var archiveId = archiveSystem.Archive(parentAgent, ArchiveReason.RuntimeInterrupted);

        // 读档——先清注册表避免 Id 冲突
        AgentRegistry.Clear();
        var loaded = Systems.ArchiveSystem.BuildAgentFromArchive(
            TestAgentFactory.TestStore, TestAgentFactory.TestStore.Load(archiveId)!, toolSourceAgent: parentAgent);

        var loadedReport = loaded.GetModules<SubAgentBackendModule>().FirstOrDefault(r => r.ChildAgentId == childAgentId);
        Assert.NotNull(loadedReport);
        Assert.Equal("parent-layer-1", loadedReport!.LayerId);
    }
}
