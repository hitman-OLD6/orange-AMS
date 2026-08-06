using Orange.Ams.Serialization;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// AnswerModule 测试——状态机派生 + AppendInquiry/FillAnswer/Close + 可见性 + 归档往返。
/// </summary>
public class AnswerModuleTests
{
    private static Agent CreateAgent()
    {
        var manager = new AiService.AiServiceManager();
        var options = new AgentOptions(
            new ConfigModule(),
            new RoleModule("TestRole", "测试", "提示", new HashSet<string>(), new HashSet<string>()),
            new InstructionModule(),
            new ContextManagerModule(),
            new ConversationModule(),
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),


            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule());
        return AgentBuilder.Create(options);
    }

    [Fact]
    public void State_Empty_Initially()
    {
        var module = new AnswerModule();
        Assert.Equal(AnswerState.Empty, module.State);
    }

    [Fact]
    public void AppendInquiry_TransitionsTo_Inquiring()
    {
        var module = new AnswerModule();
        module.AppendInquiry("q1", "{\"q\":\"询问1\"}");
        Assert.Equal(AnswerState.Inquiring, module.State);
        Assert.Equal("q1", module.GetCurrentInquiryId());
    }

    [Fact]
    public void FillAnswer_TransitionsTo_Answered()
    {
        var module = new AnswerModule();
        module.AppendInquiry("q1", "{\"q\":\"询问1\"}");
        module.FillAnswer("q1", "{\"a\":\"解答1\"}");
        Assert.Equal(AnswerState.Answered, module.State);
        Assert.Null(module.GetCurrentInquiryId());
    }

    [Fact]
    public void FillAnswer_NonExistent_Throws()
    {
        var module = new AnswerModule();
        Assert.Throws<InvalidOperationException>(() => module.FillAnswer("nope", "{}"));
    }

    [Fact]
    public void FillAnswer_AlreadyAnswered_Throws()
    {
        var module = new AnswerModule();
        module.AppendInquiry("q1", "{}");
        module.FillAnswer("q1", "{}");
        Assert.Throws<InvalidOperationException>(() => module.FillAnswer("q1", "{}"));
    }

    [Fact]
    public void Close_TransitionsTo_Closed()
    {
        var module = new AnswerModule();
        module.AppendInquiry("q1", "{}");
        module.FillAnswer("q1", "{}");
        module.Close();
        Assert.Equal(AnswerState.Closed, module.State);
    }

    [Fact]
    public void AppendInquiry_AfterClose_Reenters_Inquiring()
    {
        var module = new AnswerModule();
        module.AppendInquiry("q1", "{}");
        module.FillAnswer("q1", "{}");
        module.Close();
        Assert.Equal(AnswerState.Closed, module.State);

        module.AppendInquiry("q2", "{}");
        Assert.Equal(AnswerState.Inquiring, module.State);
        Assert.Equal("q2", module.GetCurrentInquiryId());
    }

    [Fact]
    public void GetVisibleTools_Answered_ReturnsCloseInquiry()
    {
        var module = new AnswerModule();
        module.AppendInquiry("q1", "{}");
        module.FillAnswer("q1", "{}");
        Assert.Equal(AnswerState.Answered, module.State);
        Assert.Contains("CloseInquiry", module.GetVisibleTools());
    }

    [Fact]
    public void GetVisibleTools_NotAnswered_ReturnsEmpty()
    {
        var module = new AnswerModule();
        Assert.Empty(module.GetVisibleTools());

        module.AppendInquiry("q1", "{}");
        Assert.Empty(module.GetVisibleTools());
    }

    [Fact]
    public void Archive_RoundTrip_PreservesEntries_AndState()
    {
        var agent = CreateAgent();
        var module = new AnswerModule();
        module.Register(agent);
        module.AppendInquiry("q1", "{\"q\":1}");
        module.FillAnswer("q1", "{\"a\":1}");
        module.AppendInquiry("q2", "{\"q\":2}");
        module.SetChildArchiveId("archive#1");

        var json = module.Serialize();

        var restored = new AnswerModule();
        restored.Deserialize(json);

        Assert.Equal(2, restored.GetEntries().Count);
        Assert.Equal("q1", restored.GetEntries()[0].InquiryId);
        Assert.Equal("{\"a\":1}", restored.GetEntries()[0].AnswerJson);
        Assert.Equal("q2", restored.GetEntries()[1].InquiryId);
        Assert.Null(restored.GetEntries()[1].AnswerJson);
        Assert.Equal("archive#1", restored.ChildArchiveId);
        Assert.Equal(AnswerState.Inquiring, restored.State);
    }

    [Fact]
    public void Archive_RoundTrip_PreservesClosed()
    {
        var agent = CreateAgent();
        var module = new AnswerModule();
        module.Register(agent);
        module.AppendInquiry("q1", "{}");
        module.FillAnswer("q1", "{}");
        module.Close();

        var json = module.Serialize();
        var restored = new AnswerModule();
        restored.Deserialize(json);

        Assert.Equal(AnswerState.Closed, restored.State);
    }
}
