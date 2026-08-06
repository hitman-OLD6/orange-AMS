using System.Text.Json;

using Orange.Ams.AiService;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 通用委托兼容旧委托-汇报范式冒烟测试。
/// 测试使用"快速抢占"策略：CreateBackend 启动后台子 Agent 后，
/// 在 RunDelegationLoopAsync 取消 linkedCts 之前（FlowIdle 发生 5 次前）立即 SubmitReport。
/// </summary>
public class DelegationSmokeTests : IDisposable
{
    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    private static void RegisterBuiltInDelegationsAndRoles()
    {
        if (RoleDefinitionRegistry.Get("GeneralBusinessRole") is null)
        {
            RoleDefinitionRegistry.Register(GeneralBusinessRole.Definition);
            RoleDefinitionRegistry.Register(AdapterRole.Definition);
            RoleDefinitionRegistry.Register(CodeAnalyzerRole.Definition);
            RoleDefinitionRegistry.Register(CodeImplementationRole.Definition);
            RoleDefinitionRegistry.Register(DirectoryOperationRole.Definition);
            RoleDefinitionRegistry.Register(WebResearchRole.Definition);
        }

        if (DelegationTypeRegistry.Get("GenericDelivery") is null)
        {
            DelegationTypeRegistry.Register(GenericDeliveryDelegation.Definition);
            DelegationTypeRegistry.Register(GenericOperationDelegation.Definition);
            DelegationTypeRegistry.Register(CodeAnalysisDelegation.Definition);
            DelegationTypeRegistry.Register(CodeImplementationDelegation.Definition);
            DelegationTypeRegistry.Register(DirectoryOperationDelegation.Definition);
            DelegationTypeRegistry.Register(WebResearchDelegation.Definition);
        }
    }

    private static (Agent agent, ToolRegistryModule toolRegistry) CreateDelegationAgent()
    {
        var manager = new AiServiceManager();
        var conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();
        var toolRegistry = new ToolRegistryModule();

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

    // ═══════════════════════════════════════════
    //  S1: R1 委托类型注册验证
    // ═══════════════════════════════════════════

    [Fact]
    public void GenericDelivery_Definition_Registered()
    {
        RegisterBuiltInDelegationsAndRoles();
        var def = DelegationTypeRegistry.Get("GenericDelivery");
        Assert.NotNull(def);
        Assert.Equal("GenericDelivery", def!.TypeId);
        Assert.Equal("SubAgentBackend", def.BackendDefinitionId);
        Assert.Equal(DelegationCategory.Delivery, def.DelegationCategory);
        Assert.NotNull(def.FormType);
    }

    [Fact]
    public void GenericOperation_Definition_Registered()
    {
        RegisterBuiltInDelegationsAndRoles();
        var def = DelegationTypeRegistry.Get("GenericOperation");
        Assert.NotNull(def);
        Assert.Equal("GenericOperation", def!.TypeId);
        Assert.Equal("SubAgentBackend", def.BackendDefinitionId);
        Assert.Equal(DelegationCategory.Operation, def.DelegationCategory);
        Assert.NotNull(def.FormType);
    }

    // ═══════════════════════════════════════════
    //  S2+S3+S4+S5: 完整冒烟（快速抢占策略）
    // ═══════════════════════════════════════════

    /// <summary>
    /// R2+R3+R4+R5 的合并冒烟测试——避免各测试间竞态干扰。
    /// 策略：CreateBackend 后立即轮询子 Agent 并抢占式调用 SubmitReport。
    /// 然后验证 handle 完成、DelegationBackendModule 上下文+门控、生命周期清理。
    /// </summary>
    [Fact]
    public async Task GenericDelivery_FullSmoke_LifecycleAndCompatibility()
    {
        RegisterBuiltInDelegationsAndRoles();
        var (parent, _) = CreateDelegationAgent();

        // ── R2: 创建子 Agent ──
        var def = DelegationTypeRegistry.Get("GenericDelivery")!;
        var (handle, backendModule) = DelegationBackendFactory.CreateBackend(
            parent, def, """{"goal":"smoke-full","deliverable":"verify"}""", "smoke-layer-full");

        Assert.NotNull(handle);
        Assert.NotNull(backendModule);
        Assert.IsType<SubAgentBackendModule>(backendModule);
        var subBackend = (SubAgentBackendModule)backendModule;

        // 快速轮询——拿到子 Agent 引用后立即 SubmitReport（抢占 FlowIdle 取消窗口）
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Agent? child = null;
        while (child is null && sw.Elapsed < TimeSpan.FromSeconds(5))
        {
            if (subBackend.ChildAgentId != Guid.Empty)
                child = AgentRegistry.Get(subBackend.ChildAgentId);
            await Task.Delay(10);
        }
        Assert.NotNull(child);
        Assert.Equal("GeneralBusinessRole", child!.Role!.RoleId);

        var delegationModule = child.GetModule<DelegationModule>();
        Assert.NotNull(delegationModule);
        Assert.Contains("通用交付委托", delegationModule!.FormattedDelegation);

        // ── R3: SubmitReport 工具调用 ──
        // 现在 ExecuteAsync 是纯 await childRunTask，无竞态：
        // SubmitReport → WriteReport + LinkedCts.Cancel → RunAsync 退出 → handle 完成
        var reportCtx = new ToolCallContext(
            "smoke-report", new Dictionary<string, object?>(), child);
        var result = await DelegationTools.SubmitReport(
            "Success", """{"verdict":"all-passed"}""", reportCtx);

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.True(backendModule.HasReport);
        Assert.Equal("Success", backendModule.ReportTypeId);

        // ── R3b: handle.ReportTask 完成 ──
        var report = await handle.ReportTask;
        Assert.Equal("Success", report.ReportTypeId);

        // ── R4a: DelegationBackendModule 工具门控 ──
        // 确保 ChildArchiveId 已设置（ExecuteAsync 可能异步设置，手动补齐）
        if (string.IsNullOrEmpty(backendModule.ChildArchiveId))
            backendModule.SetChildArchiveId("smoke-archive#1");
        var tools = backendModule.GetVisibleTools();
        Assert.Single(tools);
        Assert.Equal("ams_LoadAgentArchive", tools.First());

        // ── R4b: DelegationBackendModule 上下文注入 ──
        var buildSystem = parent.ContextManager!.BuildSystem
            ?? throw new InvalidOperationException("ContextBuildSystem 未创建");
        var request = buildSystem.Execute();
        var reportMessages = request.Messages
            .Where(m => m.Tags.Contains("delegation-report"))
            .ToList();
        Assert.NotEmpty(reportMessages);

        // ── R5: 子 Agent 生命周期验证 ──
        // ADR: 子 agent 归档后保持空闲态在内存，不自动销毁（销毁由桥接层 UI 入口或父 agent Destroy 触发）
        Assert.False(child.IsDestroyed);

        var lookup = AgentRegistry.Get(subBackend.ChildAgentId);
        // 子 Agent 归档后保持空闲态在内存，仍在注册表中
        Assert.NotNull(lookup);
        Assert.False(lookup.IsDestroyed);
    }
}
