using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Definitions.BuiltIn;
using Orange.Ams.Modules;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 汇报内容状态（ReportContentState）测试——R3 分支。
/// 覆盖：三态切换、Build 三分支注入、归档/读档往返、旧存档兼容、
/// OverwriteReportContent / DeleteReportContent 工具互斥、权限校验。
/// </summary>
public class ReportContentStateTests : IDisposable
{
    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    // ===== 辅助 =====

    private static void EnsureDefinitionsRegistered()
    {
        if (RoleDefinitionRegistry.Get("ContextManagerRole") is null)
            RoleDefinitionRegistry.Register(ContextManagerRole.Definition);
        if (RoleDefinitionRegistry.Get("DebugOriginRole") is null)
            RoleDefinitionRegistry.Register(DebugOriginRole.Definition);
        if (DelegationTypeRegistry.Get("ContextMaintenance") is null)
            DelegationTypeRegistry.Register(ContextMaintenanceDelegation.Definition);
    }

    private static (Agent agent, ToolRegistryModule toolRegistry) CreateAgent(RoleDefinition role)
    {
        var manager = new AiServiceManager();
        var toolRegistry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(toolRegistry.Register);
        scanner.ScanType(typeof(CompressionTools));
        scanner.ScanType(typeof(ContextMaintenanceRequestTools));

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

    /// <summary>构造已注册 + 已汇报的 InternalDelegationBackendModule。注册后重建映射（GetBackends 依赖 _backends）。</summary>
    private static InternalDelegationBackendModule CreateReportedBackend(Agent agent, string delegationId)
    {
        var backend = new InternalDelegationBackendModule(delegationId, "DebugSubAgentDelegation", "DebugTargetRole");
        agent.RegisterBackendModule(backend);
        backend.WriteReport("DebugResult", """{"result":"原始汇报内容"}""");
        return backend;
    }

    /// <summary>
    /// 建立活跃压缩上下文：注册 CompressionModule + 内部委托后端 + InternalDelegationContextModule + 重建映射。
    /// 使 RequireActiveCompressionContext() 校验通过（agent role 须为 ContextManagerRole）。
    /// </summary>
    private static void SetupActiveCompressionContext(Agent agent, string backendDelegationId = "del-compress")
    {
        // 1. CompressionModule（IsActive=true）
        var cm = new CompressionModule { IsActive = true };
        cm.Register(agent);
        agent.ContextManager!.RegisterContributor(cm);

        // 2. 内部委托后端模块（TargetRoleId=ContextManagerRole + IsActive）
        var backend = new InternalDelegationBackendModule(backendDelegationId, "ContextMaintenance", "ContextManagerRole")
        {
            IsActive = true,
        };
        agent.RegisterBackendModule(backend);

        // 3. InternalDelegationContextModule（持 BackendModule 引用）
        var contextModule = new InternalDelegationContextModule("委托内容", backend);
        contextModule.Register(agent);
        agent.ContextManager!.RegisterContributor(contextModule);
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

    // ===== 三态切换 =====

    [Fact]
    public void 初始状态_None()
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var backend = CreateReportedBackend(agent, "del-1");

        Assert.Equal(ReportContentState.None, backend.ReportContentState);
        Assert.Null(backend.ReportSummaryHint);
    }

    [Fact]
    public void OverwriteReportContent_状态置Overwritten_存储SummaryHint()
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var backend = CreateReportedBackend(agent, "del-2");

        backend.OverwriteReportContent("""{"result":"总结"}""", "细节不再重要");

        Assert.Equal(ReportContentState.Overwritten, backend.ReportContentState);
        Assert.Equal("细节不再重要", backend.ReportSummaryHint);
        Assert.Equal("""{"result":"总结"}""", backend.ReportJson);
    }

    [Fact]
    public void MarkReportContentDeleted_状态置Deleted_清空SummaryHint()
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var backend = CreateReportedBackend(agent, "del-3");
        backend.OverwriteReportContent("""{"result":"总结"}""", "hint");
        backend.WriteReport("DebugResult", """{"result":"原始汇报内容"}""");

        backend.MarkReportContentDeleted();

        Assert.Equal(ReportContentState.Deleted, backend.ReportContentState);
        Assert.Null(backend.ReportSummaryHint);
    }

    [Fact]
    public void WriteReport_复位压缩状态()
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var backend = CreateReportedBackend(agent, "del-4");
        backend.OverwriteReportContent("""{"result":"总结"}""", "hint");

        backend.WriteReport("DebugResult", """{"result":"新汇报"}""");

        Assert.Equal(ReportContentState.None, backend.ReportContentState);
        Assert.Null(backend.ReportSummaryHint);
        Assert.Equal("""{"result":"新汇报"}""", backend.ReportJson);
    }

    [Fact]
    public void ResetForReactivate_重置状态()
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var backend = CreateReportedBackend(agent, "del-5");
        backend.OverwriteReportContent("""{"result":"总结"}""", "hint");

        backend.ResetForReactivate();

        Assert.Equal(ReportContentState.None, backend.ReportContentState);
        Assert.Null(backend.ReportSummaryHint);
        Assert.False(backend.HasReport);
    }

    // ===== Build 三分支 =====

    [Fact]
    public void Build_None_注入完整汇报()
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var backend = CreateReportedBackend(agent, "del-6");

        var text = BuildInjectedText(backend);

        Assert.NotNull(text);
        Assert.Contains("## 委托汇报", text);
        Assert.DoesNotContain("已覆盖为摘要", text);
        Assert.DoesNotContain("已压缩", text);
        Assert.Contains("原始汇报内容", text);
    }

    [Fact]
    public void Build_Deleted_注入元信息标记()
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var backend = CreateReportedBackend(agent, "del-7");
        backend.MarkReportContentDeleted();

        var text = BuildInjectedText(backend);

        Assert.NotNull(text);
        Assert.Contains("## 委托汇报（已压缩）", text);
        Assert.Contains("已压缩，详见硬信息表", text);
        Assert.DoesNotContain("原始汇报内容", text);
    }

    [Fact]
    public void Build_Overwritten_注入覆盖后内容加标注()
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var backend = CreateReportedBackend(agent, "del-8");
        backend.OverwriteReportContent("""{"result":"总结内容"}""", "细节不再重要");

        var text = BuildInjectedText(backend);

        Assert.NotNull(text);
        Assert.Contains("## 委托汇报（已覆盖为摘要）", text);
        Assert.Contains("压缩说明: 细节不再重要", text);
        Assert.Contains("总结内容", text);
        Assert.DoesNotContain("原始汇报内容", text);
    }

    // ===== 归档/读档 =====

    [Fact]
    public void Archive_RoundTrip_保留Overwritten状态与SummaryHint()
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var original = CreateReportedBackend(agent, "del-9");
        original.OverwriteReportContent("""{"result":"总结"}""", "hint");

        var json = original.Serialize();
        var restored = new InternalDelegationBackendModule();
        restored.Deserialize(json);

        Assert.Equal(ReportContentState.Overwritten, restored.ReportContentState);
        Assert.Equal("hint", restored.ReportSummaryHint);
        Assert.Equal("""{"result":"总结"}""", restored.ReportJson);
    }

    [Fact]
    public void Archive_RoundTrip_保留Deleted状态()
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var original = CreateReportedBackend(agent, "del-10");
        original.MarkReportContentDeleted();

        var json = original.Serialize();
        var restored = new InternalDelegationBackendModule();
        restored.Deserialize(json);

        Assert.Equal(ReportContentState.Deleted, restored.ReportContentState);
    }

    [Fact]
    public void Archive_旧存档bool字段_兼容读取()
    {
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);
        var original = CreateReportedBackend(agent, "del-11");

        var node = original.Serialize();

        // 模拟旧存档：移除 reportContentState/reportSummaryHint 字段，仅保留 isReportContentDeleted
        RemoveKeysRecursively(node, "reportContentState");
        RemoveKeysRecursively(node, "reportSummaryHint");

        var restored = new InternalDelegationBackendModule();
        restored.Deserialize(node);

        // 无 reportContentState + isReportContentDeleted=false → None
        Assert.Equal(ReportContentState.None, restored.ReportContentState);
    }

    private static void RemoveKeysRecursively(System.Text.Json.Nodes.JsonNode? node, string key)
    {
        if (node is System.Text.Json.Nodes.JsonObject obj)
        {
            obj.Remove(key);
            foreach (var child in obj.Select(kv => kv.Value).ToList())
                RemoveKeysRecursively(child, key);
        }
        else if (node is System.Text.Json.Nodes.JsonArray arr)
        {
            foreach (var child in arr.ToList())
                RemoveKeysRecursively(child, key);
        }
    }

    private static string? ErrorMessageOf(ToolResult result)
        => result.Status == ToolResultStatus.Error ? result.ErrorMessage : null;

    // ===== 工具互斥 =====

    [Fact]
    public void OverwriteReportContent_工具_正常覆盖()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(ContextManagerRole.Definition);
        SetupActiveCompressionContext(agent);
        var backend = CreateReportedBackend(agent, "del-12");

        var ctx = new ToolCallContext("call-1", new Dictionary<string, object?>(), agent, layerId: null);
        var result = CompressionTools.OverwriteReportContent("del-12", """{"result":"总结"}""", "hint", ctx);

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Equal(ReportContentState.Overwritten, backend.ReportContentState);
        Assert.Equal("hint", backend.ReportSummaryHint);
    }

    [Fact]
    public void DeleteReportContent_对Overwritten状态_返回错误()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(ContextManagerRole.Definition);
        SetupActiveCompressionContext(agent);
        var backend = CreateReportedBackend(agent, "del-13");
        backend.OverwriteReportContent("""{"result":"总结"}""", null);

        var ctx = new ToolCallContext("call-2", new Dictionary<string, object?>(), agent, layerId: null);
        var result = CompressionTools.DeleteReportContent("del-13", ctx);

        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("已被覆盖", result.ErrorMessage);
    }

    [Fact]
    public void OverwriteReportContent_对Deleted状态_返回错误()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(ContextManagerRole.Definition);
        SetupActiveCompressionContext(agent);
        var backend = CreateReportedBackend(agent, "del-14");
        backend.MarkReportContentDeleted();

        var ctx = new ToolCallContext("call-3", new Dictionary<string, object?>(), agent, layerId: null);
        var result = CompressionTools.OverwriteReportContent("del-14", """{"result":"总结"}""", null, ctx);

        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("已被删除", result.ErrorMessage);
    }

    [Fact]
    public void OverwriteReportContent_非ContextManagerRole_权限拒绝()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        // 注册 CompressionModule 但无活跃委托上下文 + 非 ContextManagerRole → 权限拒绝
        var cm = new CompressionModule();
        cm.Register(agent);
        agent.ContextManager!.RegisterContributor(cm);

        var ctx = new ToolCallContext("call-4", new Dictionary<string, object?>(), agent, layerId: null);
        var result = CompressionTools.OverwriteReportContent("del-15", """{"result":"总结"}""", null, ctx);

        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("没有活跃的上下文维护内部委托", result.ErrorMessage);
    }

    [Fact]
    public void ListCompletedReports_返回reportContentState字段()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(ContextManagerRole.Definition);
        SetupActiveCompressionContext(agent);
        var backend = CreateReportedBackend(agent, "del-16");
        backend.OverwriteReportContent("""{"result":"总结"}""", "hint");

        var ctx = new ToolCallContext("call-5", new Dictionary<string, object?>(), agent, layerId: null);
        var result = CompressionTools.ListCompletedReports(ctx);

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("Overwritten", result.ResultJson);
        Assert.Contains("reportContentState", result.ResultJson);
        Assert.DoesNotContain("isReportContentDeleted", result.ResultJson);
    }
}
