using System.Text.Json;

using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 委托工具测试（阶段 4）——DelegationTools 4 工具 + Schema 校验。
/// </summary>
public class DelegationToolsTests : IDisposable
{
    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    /// <summary>创建带委托能力的测试 Agent（注册委托类型 + 委托工具）。</summary>
    private static (Agent agent, ToolRegistryModule toolRegistry) CreateAgentWithDelegation()
    {
        var manager = new AiService.AiServiceManager();
        var conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();
        var toolRegistry = new ToolRegistryModule();

        // 注册 DelegationTools
        var scanner = new ToolReflectionScanner(toolRegistry.Register);
        scanner.ScanType(typeof(DelegationTools));

        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(AdapterRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            new AiServiceModule(manager),
            toolRegistry,
            new DelegationHandlerModule(),


            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule());
        var agent = AgentBuilder.Create(options);
        return (agent, toolRegistry);
    }

    /// <summary>创建无委托能力的测试 Agent（使用 NoDelegationTestRole）。</summary>
    private static Agent CreateAgentWithoutDelegation()
    {
        var manager = new AiService.AiServiceManager();
        var conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();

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
        return AgentBuilder.Create(options);
    }

    [Fact]
    public void ListDelegation_WithAllowedTypes()
    {
        // 注册委托类型
        DelegationTypeRegistry.Register(CodeAnalysisDelegation.Definition);
        DelegationTypeRegistry.Register(CodeImplementationDelegation.Definition);

        var (agent, _) = CreateAgentWithDelegation();
        var context = new ToolCallContext("call-1", new Dictionary<string, object?>(), agent);

        var result = DelegationTools.ListDelegation(context);

        // result 是匿名对象，序列化后检查
        var json = JsonSerializer.Serialize(result);
        Assert.Contains("CodeAnalysis", json);
        Assert.Contains("CodeImplementation", json);
    }

    [Fact]
    public void ListDelegation_NoCapability()
    {
        DelegationTypeRegistry.Register(CodeAnalysisDelegation.Definition);

        var agent = CreateAgentWithoutDelegation();
        var context = new ToolCallContext("call-2", new Dictionary<string, object?>(), agent);

        var result = DelegationTools.ListDelegation(context);

        var json = JsonSerializer.Serialize(result);
        Assert.Contains("\"delegations\":[]", json);
    }

    [Fact]
    public void GetDelegationSchema_Accessible()
    {
        DelegationTypeRegistry.Register(CodeAnalysisDelegation.Definition);

        var (agent, _) = CreateAgentWithDelegation();
        var args = new Dictionary<string, object?> { ["delegationType"] = "CodeAnalysis" };
        var context = new ToolCallContext("call-3", args, agent);

        var result = DelegationTools.GetDelegationSchema("CodeAnalysis", context);

        var json = JsonSerializer.Serialize(result);
        Assert.Contains("delegationSchema", json);
        Assert.DoesNotContain("reportTypes", json);
        Assert.Contains("CodeAnalysis", json);
    }

    [Fact]
    public void GetDelegationSchema_Inaccessible()
    {
        DelegationTypeRegistry.Register(CodeAnalysisDelegation.Definition);

        var agent = CreateAgentWithoutDelegation();
        var args = new Dictionary<string, object?> { ["delegationType"] = "CodeAnalysis" };
        var context = new ToolCallContext("call-4", args, agent);

        var result = DelegationTools.GetDelegationSchema("CodeAnalysis", context);

        Assert.IsType<ToolResult>(result);
        var toolResult = (ToolResult)result;
        Assert.Equal(ToolResultStatus.Error, toolResult.Status);
    }

    [Fact]
    public void SubmitDelegation_InvalidJson()
    {
        DelegationTypeRegistry.Register(CodeAnalysisDelegation.Definition);
        RoleDefinitionRegistry.Register(CodeAnalyzerRole.Definition);

        var (agent, _) = CreateAgentWithDelegation();
        var args = new Dictionary<string, object?>
        {
            ["delegationType"] = "CodeAnalysis",
            ["delegationJson"] = "not-valid-json",
        };
        var context = new ToolCallContext("call-5", args, agent);

        var result = DelegationTools.SubmitDelegation("CodeAnalysis", "not-valid-json", null, false, null, null, null, context);

        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("JSON", result.ErrorMessage!);
    }

    [Fact]
    public void SubmitDelegation_InaccessibleType()
    {
        DelegationTypeRegistry.Register(CodeAnalysisDelegation.Definition);

        var agent = CreateAgentWithoutDelegation();
        var args = new Dictionary<string, object?>
        {
            ["delegationType"] = "CodeAnalysis",
            ["delegationJson"] = "{\"goal\":\"test\"}",
        };
        var context = new ToolCallContext("call-6", args, agent);

        var result = DelegationTools.SubmitDelegation("CodeAnalysis", "{\"goal\":\"test\"}", null, false, null, null, null, context);

        Assert.Equal(ToolResultStatus.Error, result.Status);
    }

    [Fact]
    public async Task SubmitReport_NoDelegationModule()
    {
        var agent = CreateAgentWithoutDelegation();
        var args = new Dictionary<string, object?>
        {
            ["reportJson"] = "{\"status\":\"success\",\"summary\":\"done\"}",
        };
        var context = new ToolCallContext("call-7", args, agent);

        var result = await DelegationTools.SubmitReport("Success", "{\"status\":\"success\",\"summary\":\"done\"}", null, context);

        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("无活跃委托", result.ErrorMessage!);
    }

    [Fact]
    public async Task SubmitReport_有DelegationModule_写自己并返回Success()
    {
        // 创建有 DelegationModule 的 Agent
        var agent = CreateAgentWithoutDelegation();
        var linkedCts = new CancellationTokenSource();
        var tempAgent = TestAgentFactory.Create();
        var delegationModule = new DelegationModule("test-del", "TestDelegation", "委托内容", linkedCts, tempAgent.Id);
        delegationModule.Register(agent);

        var args = new Dictionary<string, object?>
        {
            ["reportJson"] = "{\"status\":\"unknown_status\",\"summary\":\"done\"}",
        };
        var context = new ToolCallContext("call-8", args, agent);

        var result = await DelegationTools.SubmitReport("Unknown", "{\"status\":\"unknown_status\",\"summary\":\"done\"}", null, context);

        // 服务化后（Q9 裁定 a）：SubmitReport 写自己的 DelegationModule，不再校验汇报类型合法性
        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.True(delegationModule.HasReport);
        Assert.Equal("Unknown", delegationModule.ReportTypeId);

        linkedCts.Dispose();
    }
}
