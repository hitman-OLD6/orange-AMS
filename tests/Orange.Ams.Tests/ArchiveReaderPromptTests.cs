using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 归档阅读器提示词注入测试（R1/R2）——验证失败汇报 + ChildArchiveId 非空时
/// Build() 注入 archive_reader.py 分析提示，成功汇报/无归档/非法归档 ID 不注入。
/// </summary>
public class ArchiveReaderPromptTests : IDisposable
{
    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    private static (Agent agent, ToolRegistryModule toolRegistry) CreateAgent(RoleDefinition role)
    {
        var manager = new AiServiceManager();
        var toolRegistry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(toolRegistry.Register);
        scanner.ScanType(typeof(DelegationTools));
        scanner.ScanType(typeof(InternalDelegationTriggerTools));

        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(role),
            new InstructionModule(),
            new ContextManagerModule(),
            new ConversationModule(),
            new AiServiceModule(manager),
            toolRegistry,
            new DelegationHandlerModule(),
            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule());
        return (AgentBuilder.Create(options), toolRegistry);
    }

    /// <summary>构造已注册（Owner 非空）+ 已汇报 + 已设归档 ID 的模块类委托后端。</summary>
    private static InternalDelegationBackendModule CreateReportedBackend(
        Agent agent, string reportTypeId, string? childArchiveId)
    {
        var backend = new InternalDelegationBackendModule(
            "del-archive-reader", "DebugSubAgentDelegation", "DebugTargetRole");
        agent.RegisterBackendModule(backend);
        backend.SetChildArchiveId(childArchiveId);
        backend.WriteReport(reportTypeId, """{"result":"x"}""");
        return backend;
    }

    /// <summary>执行 Build() 并提取注入的汇报文本（无注入返回 null）。</summary>
    private static string? BuildInjectedText(DelegationBackendModule backend)
    {
        var operations = new ContextOperationContainer();
        var result = backend.Build(operations, new BuildContext());
        var injectOp = result.Operations.OfType<InjectOperation>().FirstOrDefault();
        if (injectOp is null)
            return null;
        return injectOp.Entry.ToMessages().FirstOrDefault()?
            .Fragments.FirstOrDefault()?.Content;
    }

    // ═══════════════════════════════════════════
    //  失败汇报 → 注入
    // ═══════════════════════════════════════════

    [Fact]
    public void FailureReport_WithArchiveId_InjectsAnalysisHint()
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var childAgentId = Guid.NewGuid();
        var version = 3;
        var archiveId = $"{childAgentId}#{version}";

        var backend = CreateReportedBackend(agent, "Failure", archiveId);
        var text = BuildInjectedText(backend);

        Assert.NotNull(text);
        Assert.Contains("失败汇报分析", text);
        // CLI 用法两步
        Assert.Contains("tools/archive_reader.py --file", text);
        Assert.Contains("--entry N", text);
        // 归档路径含父 agentId/子 agentId/version
        Assert.Contains($".ams/archives/{agent.Id}/children/{childAgentId}/{version}.json", text);
        // 决策指引（唤醒 vs 新建委托）
        Assert.Contains("LoadAgentArchive", text);
        Assert.Contains("新建委托", text);
        // 现有唤醒提示保留
        Assert.Contains("子 Agent 归档 ID", text);
    }

    [Theory]
    [InlineData("UserInterrupted")]
    [InlineData("Impossible")]
    [InlineData("CapabilityGap")]
    public void FailureTypes_AllInjectAnalysisHint(string reportTypeId)
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var backend = CreateReportedBackend(agent, reportTypeId, $"{Guid.NewGuid()}#1");

        var text = BuildInjectedText(backend);

        Assert.NotNull(text);
        Assert.Contains("失败汇报分析", text);
    }

    // ═══════════════════════════════════════════
    //  成功/无归档/非法 ID → 不注入
    // ═══════════════════════════════════════════

    [Theory]
    [InlineData("Success")]
    [InlineData("Delivered")]
    public void SuccessReports_DoNotInjectAnalysisHint(string reportTypeId)
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var backend = CreateReportedBackend(agent, reportTypeId, $"{Guid.NewGuid()}#1");

        var text = BuildInjectedText(backend);

        Assert.NotNull(text);
        Assert.DoesNotContain("失败汇报分析", text);
        // 现有归档提示仍保留
        Assert.Contains("子 Agent 归档 ID", text);
    }

    [Fact]
    public void FailureReport_WithoutArchiveId_DoesNotInject()
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var backend = CreateReportedBackend(agent, "Failure", null);

        var text = BuildInjectedText(backend);

        // 无归档 ID：仅有基础汇报，无失败分析
        Assert.NotNull(text);
        Assert.DoesNotContain("失败汇报分析", text);
        Assert.DoesNotContain("archive_reader.py", text);
    }

    [Fact]
    public void FailureReport_InvalidArchiveId_NoThrowAndNoInject()
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var backend = CreateReportedBackend(agent, "Failure", "not-an-archive-id");

        var text = BuildInjectedText(backend);

        // 解析防御：不抛异常，仅保留基础归档提示
        Assert.NotNull(text);
        Assert.DoesNotContain("失败汇报分析", text);
        Assert.Contains("子 Agent 归档 ID", text);
    }

    // ═══════════════════════════════════════════
    //  无 Owner（展示/未注册）→ 回退路径
    // ═══════════════════════════════════════════

    [Fact]
    public void FailureReport_WithoutOwner_UsesFallbackPath()
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var childAgentId = Guid.NewGuid();
        var archiveId = $"{childAgentId}#5";

        // 不注册到 agent（Owner 为 null）→ 回退 `.ams/archives/{子}/{version}.json`
        var backend = new InternalDelegationBackendModule(
            "del-no-owner", "DebugSubAgentDelegation", "DebugTargetRole");
        backend.SetChildArchiveId(archiveId);
        backend.WriteReport("Failure", """{"result":"x"}""");

        var text = BuildInjectedText(backend);

        Assert.NotNull(text);
        Assert.Contains("失败汇报分析", text);
        Assert.Contains($".ams/archives/{childAgentId}/5.json", text);
        Assert.DoesNotContain("/children/", text);
    }
}
