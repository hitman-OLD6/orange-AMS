using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Handles;
using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// ReplyParseSystem 单元测试——验证 AiResponse 解析 + if_wait/layer 提取。
/// </summary>
public class ReplyParseSystemTests
{
    private static Agent CreateAgent(out ConversationModule conversation)
    {
        var manager = new AiServiceManager();
        conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();
        var toolRegistry = new ToolRegistryModule();

        // 注册测试工具
        toolRegistry.Register(new ToolFunctionFromDelegate(
            "test",
            "echo",
            "回显工具",
            new List<ToolParameter> { new("msg", "消息", typeof(string)) },
            typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, $"\"{ctx.GetArgument<string>("msg")}\""))));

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
        agent.AgentTask = new AgentTask(agent); // 测试环境注入 AT（句柄中心重构后依赖）
        return agent;
    }

    [Fact]
    public async Task ParseAsync_无工具调用_只追加ParseResultEntry()
    {
        var agent = CreateAgent(out var conversation);
        var parseSystem = conversation.ParseSystem!;

        var response = new AiResponse("你好", null, null, null);

        var result = await parseSystem.ParseAsync(response, CancellationToken.None);

        Assert.False(result.HasToolCalls);
        Assert.Single(conversation.Entries);
        var entry = conversation.Entries[0] as ParseResultEntry;
        Assert.NotNull(entry);
        Assert.NotNull(entry!.AssistantRecord);
        Assert.Equal("你好", entry.AssistantRecord!.Content);
    }

    [Fact]
    public async Task ParseAsync_有工具调用_创建Handle并执行()
    {
        var agent = CreateAgent(out var conversation);
        var parseSystem = conversation.ParseSystem!;

        var toolCalls = new List<MessageToolCall>
        {
            new("tc-1", "echo", """{"msg":"hello"}""")
        };
        var response = new AiResponse("调用工具", null, toolCalls, null);

        var result = await parseSystem.ParseAsync(response, CancellationToken.None);

        Assert.True(result.HasToolCalls);

        // fire-and-forget：等待 Handle 完成
        await Task.Delay(200);

        // ParseResultEntry 应含 1 助手 + 1 tool_call + 1 tool_result（执行后）
        var entry = conversation.Entries[0] as ParseResultEntry;
        Assert.NotNull(entry);
        var messages = entry!.ToMessages();
        Assert.Equal(3, messages.Count);
        Assert.Contains("assistant", messages[0].Tags);
        Assert.Contains("tool_call", messages[1].Tags);
        Assert.Contains("tool_result", messages[2].Tags);
    }

    [Fact]
    public async Task ParseAsync_if_wait不再是协议参数()
    {
        var agent = CreateAgent(out var conversation);
        var parseSystem = conversation.ParseSystem!;

        // ADR 0024：if_wait 已废弃，不再作为协议参数提取/剥离
        // 它会作为普通参数留在 cleanArgs 中，但不影响工具执行
        var toolCalls = new List<MessageToolCall>
        {
            new("tc-1", "echo", """{"msg":"hi","if_wait":false}""")
        };
        var response = new AiResponse("调用工具", null, toolCalls, null);

        var result = await parseSystem.ParseAsync(response, CancellationToken.None);

        Assert.True(result.HasToolCalls);

        // fire-and-forget：等待 Handle 完成
        await Task.Delay(200);

        var entry = conversation.Entries[0] as ParseResultEntry;
        Assert.NotNull(entry);
        var messages = entry!.ToMessages();
        Assert.Equal(3, messages.Count);
    }

    [Fact]
    public async Task ParseAsync_提取layer参数()
    {
        var agent = CreateAgent(out var conversation);
        var parseSystem = conversation.ParseSystem!;

        // layer 参数
        var toolCalls = new List<MessageToolCall>
        {
            new("tc-1", "echo", """{"msg":"hi","layer":"custom-layer"}""")
        };
        var response = new AiResponse("调用工具", null, toolCalls, null);

        var result = await parseSystem.ParseAsync(response, CancellationToken.None);

        Assert.True(result.HasToolCalls);

        // fire-and-forget：等待 Handle 完成
        await Task.Delay(200);

        var entry = conversation.Entries[0] as ParseResultEntry;
        Assert.NotNull(entry);
        // 验证工具执行成功（layer 参数被提取后不影响执行）
        var messages = entry!.ToMessages();
        Assert.Equal(3, messages.Count);
    }

    [Fact]
    public async Task ParseAsync_清理后的参数传递给工具()
    {
        var agent = CreateAgent(out var conversation);
        var parseSystem = conversation.ParseSystem!;

        // 含 if_wait 和 layer 参数的工具调用
        var toolCalls = new List<MessageToolCall>
        {
            new("tc-1", "test_echo", """{"msg":"hello","if_wait":true,"layer":"L1"}""")
        };
        var response = new AiResponse("调用工具", null, toolCalls, null);

        await parseSystem.ParseAsync(response, CancellationToken.None);

        // fire-and-forget：等待 Handle 完成
        await Task.Delay(200);

        var entry = conversation.Entries[0] as ParseResultEntry;
        Assert.NotNull(entry);
        var messages = entry!.ToMessages();

        // tool_result 应含 "hello"（layer 被清理后 msg 参数正确传递）
        var resultMsg = messages.First(m => m.Tags.Contains("tool_result"));
        Assert.Contains("hello", resultMsg.Fragments.First().Content);
    }
}
