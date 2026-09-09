using Orange.Ams;
using Orange.Ams.Serialization;
using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// ContextBuildSystem 单元测试——验证贡献者链式调用 + AiRequest 组装。
/// </summary>
public class ContextBuildSystemTests
{
    private static Agent CreateAgentWithContextManager(out ContextManagerModule contextManager, out ConversationModule conversation)
    {
        var manager = new AiServiceManager();
        conversation = new ConversationModule();
        contextManager = new ContextManagerModule();
        var toolRegistry = new ToolRegistryModule();

        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(TestHelpers.NoDelegationTestRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            new AiServiceModule(manager),
            toolRegistry,
            new DelegationHandlerModule(),


            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule());
        var agent = AgentBuilder.Create(options);
        // Agent 构造函数自动注册 Role/Instruction/Conversation 贡献者
        return agent;
    }

    [Fact]
    public void Execute_自动注册贡献者_产出系统与指令消息()
    {
        var manager = new AiServiceManager();
        var contextManager = new ContextManagerModule();
        var conversation = new ConversationModule();

        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(TestHelpers.NoDelegationTestRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),


            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule());
        var agent = AgentBuilder.Create(options);
        // Agent 构造函数自动注册 Role/Instruction/Conversation 贡献者

        var buildSystem = new Systems.ContextBuildSystem(contextManager, agent);
        var request = buildSystem.Execute();

        // grill-context-section-ordering：Instruction 基础指令贡献唯一 system（system section），
        // Role 贡献 role-prompt（user），Conversation 无条目。消息按 SectionOrder：system → role-prompt。
        Assert.Equal(2, request.Messages.Count);
        Assert.Equal("system", request.Messages[0].Author.Label);
        Assert.Equal("user", request.Messages[1].Author.Label);
        Assert.Null(request.Tools);
    }

    [Fact]
    public void Execute_有TestContextContributor_注入系统提示词()
    {
        var manager = new AiServiceManager();
        var contextManager = new ContextManagerModule();
        var conversation = new ConversationModule();
        var testContributor = new TestContextContributorModule("你是一个助手");

        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(TestHelpers.NoDelegationTestRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),


            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule());
        var agent = AgentBuilder.Create(options);
        // Agent 自动注册 Role/Instruction/Conversation，再手动注册 testContributor
        contextManager.RegisterContributor(testContributor);

        var buildSystem = new Systems.ContextBuildSystem(contextManager, agent);
        var request = buildSystem.Execute();

        // grill-context-section-ordering：Instruction 基础指令（system）+ Role role-prompt（user）+ testContributor role-prompt（user）= 3 条消息
        Assert.Equal(3, request.Messages.Count);
        Assert.Equal("system", request.Messages[0].Author.Label);
        Assert.Equal("user", request.Messages[1].Author.Label);
        Assert.Equal("user", request.Messages[2].Author.Label);
    }

    [Fact]
    public void Execute_ConversationModule注入条目_消息按序出现()
    {
        var agent = CreateAgentWithContextManager(out _, out var conversation);

        // 添加用户输入条目
        var userRecord = new Orange.Ams.Context.Records.UserRecord("u-1", "你好", DateTime.MinValue);
        var entry = new UserInputEntry("build-u1", userRecord);
        conversation.AddEntry(entry);

        var buildSystem = new Systems.ContextBuildSystem(agent.ContextManager!, agent);
        var request = buildSystem.Execute();

        // grill-context-section-ordering：Instruction（system）+ Role role-prompt（user）+ Conversation（user）= 3 条消息
        Assert.Equal(3, request.Messages.Count);
        Assert.Equal("system", request.Messages[0].Author.Label);
        Assert.Equal("user", request.Messages[1].Author.Label);
        Assert.Equal("user", request.Messages[2].Author.Label);
    }

    [Fact]
    public void Execute_工具注入到AiRequest()
    {
        var manager = new AiServiceManager();
        var contextManager = new ContextManagerModule();
        var conversation = new ConversationModule();
        var toolRegistry = new ToolRegistryModule();
        toolRegistry.Register(new ToolFunctionFromDelegate(
            "test",
            "test_tool",
            "测试工具",
            new List<ToolParameter>(),
            typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, "\"ok\""))));
        toolRegistry.RegisterVisibilityContributor(new MockToolVisibilityContributor("test_test_tool"));

        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(GeneralBusinessRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            new AiServiceModule(manager),
            toolRegistry,
            new DelegationHandlerModule(),


            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule());
        var agent = AgentBuilder.Create(options);

        var buildSystem = new Systems.ContextBuildSystem(contextManager, agent);
        var request = buildSystem.Execute();

        // 工具应注入到 AiRequest（简化模型：不注入 layer 协议参数）
        Assert.NotNull(request.Tools);
        Assert.Single(request.Tools!);
        Assert.Equal("test_test_tool", request.Tools![0].Name);
        // 验证不含 layer（简化模型已移除）
        Assert.DoesNotContain(request.Tools![0].Parameters, p => p.Name == "if_wait");
        Assert.DoesNotContain(request.Tools![0].Parameters, p => p.Name == "layer");
    }

    [Fact]
    public void Execute_RequestOptions来自AiServiceModule()
    {
        var manager = new AiServiceManager();
        var contextManager = new ContextManagerModule();
        var conversation = new ConversationModule();
        var aiServiceModule = new AiServiceModule(manager);
        aiServiceModule.RequestOptions = new AiRequestOptions(0.5, 2048, 0.9);

        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(GeneralBusinessRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            aiServiceModule,
            new ToolRegistryModule(),
            new DelegationHandlerModule(),


            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule());
        var agent = AgentBuilder.Create(options);

        var buildSystem = new Systems.ContextBuildSystem(contextManager, agent);
        var request = buildSystem.Execute();

        Assert.Equal(0.5, request.Options.Temperature);
        Assert.Equal(2048, request.Options.MaxTokens);
        Assert.Equal(0.9, request.Options.TopP);
    }

    [Fact]
    public void Execute_连续UserInputEntry_合并为一条user消息()
    {
        var agent = CreateAgentWithContextManager(out _, out var conversation);

        // 连续两条用户消息（删除中间助手消息后的场景）
        conversation.AddEntry(new UserInputEntry("build-u1",
            new Orange.Ams.Context.Records.UserRecord("u-1", "第一条", DateTime.MinValue)));
        conversation.AddEntry(new UserInputEntry("build-u2",
            new Orange.Ams.Context.Records.UserRecord("u-2", "第二条", DateTime.MinValue)));

        var buildSystem = new Systems.ContextBuildSystem(agent.ContextManager!, agent);
        var request = buildSystem.Execute();

        // 连续 user 消息合并为一条（用 user tag 过滤，排除 inquiry-protocol 等系统注入消息）
        var userMessages = request.Messages
            .Where(m => m.Author == AuthorRole.User && m.Tags.Contains(ToolTags.User))
            .ToList();
        Assert.Single(userMessages);
        Assert.Equal(2, userMessages[0].Fragments.Count);
        Assert.Equal("第一条", userMessages[0].Fragments[0].Content);
        Assert.Equal("第二条", userMessages[0].Fragments[1].Content);
    }

    [Fact]
    public void Execute_用户与助手消息交替_不合并()
    {
        var agent = CreateAgentWithContextManager(out _, out var conversation);

        // user + assistant + user：中间有助手消息，不应合并
        conversation.AddEntry(new UserInputEntry("build-u1",
            new Orange.Ams.Context.Records.UserRecord("u-1", "第一条", DateTime.MinValue)));
        var assistantEntry = new ParseResultEntry("build-a1");
        assistantEntry.SetAssistantRecord(
            new Orange.Ams.Context.Records.AssistantRecord("a-1", "回复", DateTime.MinValue));
        conversation.AddEntry(assistantEntry);
        conversation.AddEntry(new UserInputEntry("build-u2",
            new Orange.Ams.Context.Records.UserRecord("u-2", "第二条", DateTime.MinValue)));

        var buildSystem = new Systems.ContextBuildSystem(agent.ContextManager!, agent);
        var request = buildSystem.Execute();

        // 中间有助手消息时，两条 user 消息各自独立（不合并）
        var userMessages = request.Messages
            .Where(m => m.Author == AuthorRole.User && m.Tags.Contains(ToolTags.User))
            .ToList();
        Assert.Equal(2, userMessages.Count);
        Assert.Equal("第一条", userMessages[0].Fragments[0].Content);
        Assert.Equal("第二条", userMessages[1].Fragments[0].Content);
    }
}
