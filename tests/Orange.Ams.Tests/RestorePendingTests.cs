using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 读档恢复流程状态测试（ADR 0027）——验证 RestoreFlowState 分类恢复：
/// 情况1（空闲）不触发流程；情况2（工具执行中）重试 pending 工具。
/// </summary>
public class RestorePendingTests : IDisposable
{
    public void Dispose() => AgentRegistry.Clear();

    private static ToolFunction CreateEchoTool()
    {
        return new ToolFunctionFromDelegate(
            "test",
            "echo",
            "回显",
            new List<ToolParameter> { new("msg", "消息", typeof(string)) },
            typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, $"\"{ctx.GetArgument<string>("msg")}\"")));
    }

    [Fact]
    public async Task 情况1_空闲存档_读档不触发流程()
    {
        var store = TestAgentFactory.TestStore;
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool());
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);

        // 无 pending 工具——空闲状态归档
        var archiveSystem = agent.Archive!.ArchiveSystem!;
        var archiveId = archiveSystem.Archive(agent, ArchiveReason.RuntimeInterrupted);

        // 读档（先清注册表避免与原 agent Id 冲突；原 agent 对象仍提供工具注入）
        AgentRegistry.Clear();
        var loaded = Systems.ArchiveSystem.BuildAgentFromArchive(store, store.Load(archiveId)!, toolSourceAgent: agent);

        // 情况1：无 pending → ArchivedBlockingLayers 为空 → 不触发流程
        Assert.Empty(loaded.AgentFlow!.ArchivedBlockingLayers);

        // Channel 无 LayerCompleteSignal 投递（不触发流程）
        Assert.False(loaded.AgentFlow!.Reader.TryRead(out _));

        await Task.CompletedTask;
    }

    [Fact]
    public async Task 情况2A_阻塞非委托pending_读档重试并投递LayerCompleteSignal()
    {
        var store = TestAgentFactory.TestStore;
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool());
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);

        // 构造 pending 工具状态：ParseResultEntry + pending ToolResultRecord
        var entry = new ParseResultEntry("build-1");
        var call = new ToolCallRecord("build-1#call-tc1", "tc-1", "test_echo", """{"msg":"restored"}""", DateTime.MinValue);
        entry.RegisterToolCall(call);
        entry.SetToolResult("tc-1", ToolResult.Pending("tc-1").ProduceResultRecord(entry.BuildId, DateTime.MinValue));
        agent.Conversation!.AddEntry(entry);

        // 注册 pending handle 到 layer（模拟存档时的运行时状态）
        string layerId = registry.AllocateLayer();
        var handle = new ToolCallHandle("tc-1", "test_echo", """{"msg":"restored"}""", entry, CancellationToken.None, TimeSpan.FromSeconds(60));
        registry.RegisterToolCall(layerId, handle);

        // 归档（pending handle 会在 GetLayerSnapshots 中记录）
        var archiveSystem = agent.Archive!.ArchiveSystem!;
        var archiveId = archiveSystem.Archive(agent, ArchiveReason.RuntimeInterrupted);

        // 读档（RestoreFlowState 会调 RestorePendingAsync 重试）——先清注册表避免 Id 冲突
        AgentRegistry.Clear();
        var loaded = Systems.ArchiveSystem.BuildAgentFromArchive(store, store.Load(archiveId)!, toolSourceAgent: agent);

        // 验证 ArchivedBlockingLayers 含该 layer
        var archived = loaded.AgentFlow!.ArchivedBlockingLayers;
        Assert.Single(archived);

        // echo 不在 GeneralBusinessRole 白名单——BuildAgentFromArchive 的 InjectRuntimeDependencies 未注册它，
        // 首次 RestoreFlowState（BuildAgentFromArchive 内）跳过。手动注册 echo 后重新触发 RestoreFlowState。
        loaded.ToolRegistry!.Register(CreateEchoTool());
        Systems.ArchiveSystem.RestoreFlowState(loaded);

        // 等待重试的 Handle 完成 + 投递 LayerCompleteSignal（阻塞 layer 完成投递）
        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        FlowSignal? signal = null;
        while (!waitCts.IsCancellationRequested)
        {
            if (loaded.AgentFlow!.Reader.TryRead(out signal))
                break;
            await Task.Delay(50, waitCts.Token);
        }

        Assert.NotNull(signal);
        var layerSignal = Assert.IsType<LayerCompleteSignal>(signal);

        // ToolResultRecord 应更新为 final
        var loadedEntry = loaded.Conversation!.Entries.OfType<ParseResultEntry>().First();
        var records = loadedEntry.GetToolRecords();
        Assert.Equal(ToolResultStatus.Success, records[0].Result!.Status);
    }

    [Fact]
    public async Task 情况2B_异步非委托pending_读档重试不投递信号()
    {
        var store = TestAgentFactory.TestStore;
        var registry = new ToolRegistryModule();
        registry.Register(CreateEchoTool());
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);

        var entry = new ParseResultEntry("build-1");
        var call = new ToolCallRecord("build-1#call-tc1", "tc-1", "test_echo", """{"msg":"async-restored"}""", DateTime.MinValue);
        entry.RegisterToolCall(call);
        entry.SetToolResult("tc-1", ToolResult.Pending("tc-1").ProduceResultRecord(entry.BuildId, DateTime.MinValue));
        agent.Conversation!.AddEntry(entry);

        string layerId = registry.AllocateLayer();
        var handle = new ToolCallHandle("tc-1", "test_echo", """{"msg":"async-restored"}""", entry, CancellationToken.None, TimeSpan.FromSeconds(60));
        registry.RegisterToolCall(layerId, handle);
        registry.GetLayerState(layerId)!.IsAsync = true; // 异步 layer

        var archiveSystem = agent.Archive!.ArchiveSystem!;
        var archiveId = archiveSystem.Archive(agent, ArchiveReason.RuntimeInterrupted);

        // 读档——先清注册表避免 Id 冲突
        AgentRegistry.Clear();
        var loaded = Systems.ArchiveSystem.BuildAgentFromArchive(store, store.Load(archiveId)!, toolSourceAgent: agent);

        // echo 不在 GeneralBusinessRole 白名单——手动注册后重新触发 RestoreFlowState
        loaded.ToolRegistry!.Register(CreateEchoTool());
        Systems.ArchiveSystem.RestoreFlowState(loaded);

        // 异步 layer 重试完成后不投递 LayerCompleteSignal
        // 等待一段时间确认 ToolResultRecord 更新为 final（重试执行了）但无信号
        var loadedEntry = loaded.Conversation!.Entries.OfType<ParseResultEntry>().First();
        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (loadedEntry.GetToolRecords()[0].Result!.Status == ToolResultStatus.Pending && !waitCts.IsCancellationRequested)
        {
            await Task.Delay(50, waitCts.Token);
        }

        // 异步工具重试完成 → final
        Assert.Equal(ToolResultStatus.Success, loadedEntry.GetToolRecords()[0].Result!.Status);

        // 等待信号投递完成
        await Task.Delay(100);

        // 无 LayerCompleteSignal 投递（可能投递 LayerIdleSignal）
        while (loaded.AgentFlow!.Reader.TryRead(out var sig))
        {
            Assert.IsNotType<LayerCompleteSignal>(sig);
        }

        await Task.CompletedTask;
    }
}
