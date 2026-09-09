using Orange.Ams.Context;
using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 委托上下文贡献测试（阶段 5）——DelegationModule/ReportModule 上下文贡献 + InstructionModule 条件贡献委托协议。
/// </summary>
public class DelegationContextTests
{
    [Fact]
    public void DelegationModule_Build_InjectsGoal()
    {
        var linkedCts = new CancellationTokenSource();
        var agent = TestAgentFactory.Create();
        var module = new DelegationModule("test-del", "TestDelegation", "委托任务内容", linkedCts, Guid.Empty);

        var operations = new ContextOperationContainer();
        var result = module.Build(operations, new BuildContext());

        Assert.Single(result.Operations);
        var op = result.Operations[0];
        Assert.IsType<InjectOperation>(op);
        var injectOp = (InjectOperation)op;
        Assert.Equal("goal", injectOp.Section);

        var messages = injectOp.Entry.ToMessages();
        Assert.Single(messages);
        Assert.Contains("委托任务内容", messages[0].Fragments[0].Content);
        Assert.Contains("SubmitReport", messages[0].Fragments[0].Content);
        Assert.Contains("delegation-goal", messages[0].Tags);

        linkedCts.Dispose();
    }

    [Fact]
    public void InstructionModule_Build_WithDelegationCapability()
    {
        // GeneralBusinessRole 有委托能力 → InstructionModule.Build() 注入基础指令 + 委托协议
        var manager = new AiService.AiServiceManager();
        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(GeneralBusinessRole.Definition),
            new InstructionModule(),
            new ContextManagerModule(),
            new ConversationModule(),
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),


            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule());
        var agent = AgentBuilder.Create(options);

        var module = agent.GetModule<InstructionModule>()!;
        var operations = new ContextOperationContainer();
        var result = module.Build(operations, new BuildContext());

        // 两步注入：基础指令（System）+ 委托协议（User + tag）
        Assert.Equal(2, result.Operations.Count);

        // 基础指令：system section（唯一 system，grill-context-section-ordering），AuthorRole.System
        var baseOp = (InjectOperation)result.Operations[0];
        Assert.Equal("system", baseOp.Section);
        var baseMessages = baseOp.Entry.ToMessages();
        Assert.Single(baseMessages);
        Assert.Equal(AuthorRole.System, baseMessages[0].Author);

        // 委托协议：instruction section，AuthorRole.User + "delegation-protocol" tag
        var protocolOp = (InjectOperation)result.Operations[1];
        Assert.Equal("instruction", protocolOp.Section);
        var protocolMessages = protocolOp.Entry.ToMessages();
        Assert.Single(protocolMessages);
        Assert.Equal(AuthorRole.User, protocolMessages[0].Author);
        Assert.Contains("delegation-protocol", protocolMessages[0].Tags);
        Assert.Contains("委托协议", protocolMessages[0].Fragments[0].Content);
        // 处理能力缺口汇报节（阶段四）：委托 ToolCreator / 继续向上传递 / 根 Agent 说明
        Assert.Contains("处理能力缺口汇报", protocolMessages[0].Fragments[0].Content);
        Assert.Contains("ToolCreator", protocolMessages[0].Fragments[0].Content);
        Assert.Contains("继续向你的上级汇报", protocolMessages[0].Fragments[0].Content);
        Assert.Contains("package_ListToolPackages", protocolMessages[0].Fragments[0].Content);
    }

    [Fact]
    public void InstructionModule_Build_NoDelegationCapability()
    {
        // NoDelegationTestRole 无委托能力 → InstructionModule.Build() 仅注入基础指令
        var manager = new AiService.AiServiceManager();
        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(TestHelpers.NoDelegationTestRole.Definition),
            new InstructionModule(),
            new ContextManagerModule(),
            new ConversationModule(),
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),


            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule());
        var agent = AgentBuilder.Create(options);

        var module = agent.GetModule<InstructionModule>()!;
        var operations = new ContextOperationContainer();
        var result = module.Build(operations, new BuildContext());

        // 仅基础指令（System），无委托协议；询问协议注入已搁置（2026-08-06）。
        // 基础指令注入 system section（grill-context-section-ordering）。
        Assert.Single(result.Operations);
        var op = (InjectOperation)result.Operations[0];
        Assert.Equal("system", op.Section);
        var messages = op.Entry.ToMessages();
        Assert.Single(messages);
        Assert.Equal(AuthorRole.System, messages[0].Author);
    }
}
