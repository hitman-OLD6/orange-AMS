using System.Reflection;
using System.Text.Json;

using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// Grill 临时 agent 机制测试（ADR 0038 D 层）：
/// D1 历史消息角色标记（GrillAnswererModule/GrillReviewerModule 注入 System 声明到 conversation 首位）；
/// D2 无工具调用强制重试（RunFlowSystem 门控，仅临时父/验收者触发）。
/// </summary>
public class GrillTempAgentContextTests
{
    // ===== D1 测试 =====

    [Fact]
    public void GrillAnswererModule_InjectHistoryRoleMarker()
    {
        // priority 90 < ConversationModule 100（保证声明注入在父历史消息之前）
        var attr = typeof(GrillAnswererModule).GetCustomAttribute<ContextContributorAttribute>();
        Assert.NotNull(attr);
        Assert.Equal(90, attr!.Priority);

        var module = new GrillAnswererModule();
        var operations = new ContextOperationContainer();
        var result = module.Build(operations, new BuildContext());

        var op = Assert.Single(result.Operations);
        var injectOp = Assert.IsType<InjectOperation>(op);
        Assert.Equal("conversation", injectOp.Section);
        var message = Assert.Single(injectOp.Entry.ToMessages());
        // grill-context-section-ordering：非唯一 system 改 user role
        Assert.Equal(AuthorRole.User, message.Author);
        Assert.Contains("history-role-marker", message.Tags);
        Assert.Contains("仅供参考", message.Fragments[0].Content);
        Assert.Contains("不是你的行为示例", message.Fragments[0].Content);
    }

    [Fact]
    public void GrillReviewerModule_InjectHistoryRoleMarker()
    {
        var attr = typeof(GrillReviewerModule).GetCustomAttribute<ContextContributorAttribute>();
        Assert.NotNull(attr);
        Assert.Equal(90, attr!.Priority);

        var module = new GrillReviewerModule();
        var operations = new ContextOperationContainer();
        var result = module.Build(operations, new BuildContext());

        var op = Assert.Single(result.Operations);
        var injectOp = Assert.IsType<InjectOperation>(op);
        Assert.Equal("conversation", injectOp.Section);
        var message = Assert.Single(injectOp.Entry.ToMessages());
        // grill-context-section-ordering：非唯一 system 改 user role
        Assert.Equal(AuthorRole.User, message.Author);
        Assert.Contains("history-role-marker", message.Tags);
        Assert.Contains("仅供参考", message.Fragments[0].Content);
    }

    [Fact]
    public void GrillReviewerModule_InjectPendingReport_ReviewInputSectionBuilds()
    {
        // 回归测试：验收者注入子 agent 汇报全文（review-input section）时，
        // 完整构建路径（ContextContainerBuilder.Build）不得因 section 不在 SectionOrder 抛异常。
        var module = new GrillReviewerModule();
        module.PendingReportTypeId = "report-success";
        module.PendingReportJson = """{"summary": "任务完成"}""";

        var operations = new ContextOperationContainer();
        var result = module.Build(operations, new BuildContext());

        // 2 个操作：history-role-marker（conversation）+ review-input
        Assert.Equal(2, result.Operations.Count);
        var reviewOp = Assert.IsType<InjectOperation>(result.Operations[1]);
        Assert.Equal("review-input", reviewOp.Section);

        // 完整构建路径不抛 InvalidOperationException，且汇报全文进入容器消息
        var container = ContextContainerBuilder.Build(result, new BuildContext());
        var messages = container.ToMessages();
        Assert.Contains(messages, m => m.Tags.Contains("review-report-input"));
        Assert.Contains(messages, m => m.Fragments.Any(f => f.Content.Contains("子 agent 提交的汇报")));
        Assert.Contains(messages, m => m.Fragments.Any(f => f.Content.Contains("report-success")));
    }

    // ===== D2 测试 =====

    /// <summary>测试用 client——恒定返回纯文本（无工具调用）。</summary>
    private sealed class PureTextClient : IAiServiceClient
    {
        public string ProviderName => "pure-text";

        public void Initialize(JsonElement config, string apiKey) { }

        public Task<AiResponse> SendAsync(AiRequest request, CancellationToken ct)
            => Task.FromResult(new AiResponse("纯文本回复，不调用任何工具", null, null, null));
    }

    private static Agent CreateAgentWithFakeClient(AiServiceManager manager)
    {
        var conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();

        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(GeneralBusinessRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),
            new ArchiveModule(TestAgentFactory.TestStore),
            new AgentFlowModule());

        return AgentBuilder.Create(options);
    }

    [Fact]
    public async Task GrillTempAgent_PureTextReply_ForcesRetry()
    {
        var manager = new AiServiceManager();
        manager.Register("svc", new PureTextClient(), 1.0, 0.1);

        var agent = CreateAgentWithFakeClient(manager);

        // 模拟临时父：注册 GrillAnswererModule（D2 门控依据）
        var answerer = new GrillAnswererModule { ChildAgentId = "child-1" };
        answerer.Register(agent);

        var debug = agent.AgentFlow!.DebugSystem!;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        var runTask = Task.Run(() => debug.RunAsync(cts.Token), cts.Token);
        debug.SubmitUserInput("子 agent 的提问");

        // 轮询等待 D2 提醒注入（纯文本回复 → 强制重试 → 提醒文本入对话）
        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        IReadOnlyList<ContainerEntry> entries = debug.GetConversationSnapshot();
        while (!waitCts.IsCancellationRequested)
        {
            entries = debug.GetConversationSnapshot();
            if (entries.OfType<UserInputEntry>().Any(e => e.Record.Content.Contains("本轮回复未包含工具调用")))
                break;
            await Task.Delay(100, waitCts.Token);
        }

        Assert.Contains(entries, e => e is UserInputEntry u && u.Record.Content.Contains("本轮回复未包含工具调用"));

        cts.Cancel();
        try { await runTask; } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task NormalAgent_PureTextReply_NoRetryReminder()
    {
        var manager = new AiServiceManager();
        manager.Register("svc", new PureTextClient(), 1.0, 0.1);

        var agent = CreateAgentWithFakeClient(manager); // 无 Grill 模块

        var debug = agent.AgentFlow!.DebugSystem!;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        var runTask = Task.Run(() => debug.RunAsync(cts.Token), cts.Token);
        debug.SubmitUserInput("你好");

        // 等待首次回复（UserInput + ParseResult）
        await debug.WaitForEntriesAsync(2, cts.Token);
        // 留出窗口确认无 D2 提醒注入
        await Task.Delay(1000);

        var entries = debug.GetConversationSnapshot();
        Assert.DoesNotContain(entries, e => e is UserInputEntry u && u.Record.Content.Contains("本轮回复未包含工具调用"));

        cts.Cancel();
        try { await runTask; } catch (OperationCanceledException) { }
    }
}
