using System.Text.Json;

using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Handles;
using Orange.Ams.Modules;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 内部委托后端迁移测试--验证后端三件套 + 通用 role 可见性 + SubmitReport 双分支 + 归档/读档。
/// </summary>
public class InternalDelegationBackendTests : IDisposable
{
    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    private static void RegisterDebugDefinitions()
    {
        // 幂等独立注册——不得用 DebugOriginRole 作为 DebugTargetRole 的注册哨兵：
        // 并行测试下其它测试类可能只注册 DebugOriginRole（如 ReportContentStateTests），
        // 若此处共享哨兵会漏注册 DebugTargetRole，导致 SwitchRole 抛 ArgumentException。
        if (RoleDefinitionRegistry.Get("DebugOriginRole") is null)
            RoleDefinitionRegistry.Register(DebugOriginRole.Definition);
        if (RoleDefinitionRegistry.Get("DebugTargetRole") is null)
            RoleDefinitionRegistry.Register(DebugTargetRole.Definition);

        if (DelegationTypeRegistry.Get("DebugInternalDelegation") is null)
        {
            DelegationTypeRegistry.Register(DebugInternalDelegation.Definition);
        }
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
        var agent = AgentBuilder.Create(options);
        agent.AgentTask = new AgentTask(agent); // 测试环境注入 AT（句柄中心重构后依赖）
        return (agent, toolRegistry);
    }

    /// <summary>等待 InternalDelegationContextModule 注册到 agent（ExecuteAsync 异步注册）。</summary>
    private static async Task<InternalDelegationContextModule> WaitForContextModuleAsync(Agent agent, int timeoutMs = 2000)
    {
        for (var i = 0; i < timeoutMs / 10; i++)
        {
            var cm = agent.GetModule<InternalDelegationContextModule>();
            if (cm is not null)
                return cm;
            await Task.Delay(10);
        }
        throw new TimeoutException("InternalDelegationContextModule 未在超时内注册");
    }

    // ═══════════════════════════════════════════
    //  模块级测试
    // ═══════════════════════════════════════════

    [Fact]
    public void BackendModule_Archive_RoundTrip_PreservesFields()
    {
        RegisterDebugDefinitions();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var original = new InternalDelegationBackendModule("del-1", "DebugInternalDelegation", "DebugTargetRole");
        original.OriginRoleId = "DebugOriginRole";
        original.IsActive = true;
        original.DelegationJson = """{"task":"test"}""";
        original.WriteReport("Success", """{"result":"done"}""");
        agent.RegisterBackendModule(original);

        var json = original.Serialize();

        var restored = new InternalDelegationBackendModule();
        restored.Deserialize(json);

        Assert.Equal("del-1", restored.DelegationId);
        Assert.Equal("DebugInternalDelegation", restored.DelegationTypeId);
        Assert.Equal("DebugTargetRole", restored.TargetRoleId);
        Assert.Equal("DebugOriginRole", restored.OriginRoleId);
        Assert.True(restored.IsActive);
        Assert.True(restored.HasReport);
        Assert.Equal("Success", restored.ReportTypeId);
        Assert.False(restored.ReportTcs.Task.IsCompleted);
    }

    [Fact]
    public void ContextModule_Build_InjectsGoalSection()
    {
        RegisterDebugDefinitions();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var backend = new InternalDelegationBackendModule("del-1", "DebugInternalDelegation", "DebugTargetRole");
        agent.RegisterBackendModule(backend);

        var contextModule = new InternalDelegationContextModule("委托内容文本", backend);
        contextModule.Register(agent);
        agent.ContextManager!.RegisterContributor(contextModule);

        var operations = new ContextOperationContainer();
        var result = contextModule.Build(operations, new BuildContext());

        var injectOp = result.Operations.OfType<InjectOperation>().Single();
        Assert.Equal("goal", injectOp.Section);
        var messages = injectOp.Entry.ToMessages();
        Assert.Single(messages);
        Assert.Contains("delegation-goal", messages[0].Tags);
        Assert.Contains("delegation_SubmitReport", messages[0].Fragments[0].Content);
    }

    [Fact]
    public void ContextModule_静态化_不再贡献工具可见性()
    {
        // ADR 0041：delegation 包由 Role 白名单静态提供，contextModule 不再实现 IToolVisibilityContributor
        RegisterDebugDefinitions();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var backend = new InternalDelegationBackendModule("del-1", "DebugInternalDelegation", "DebugTargetRole");
        agent.RegisterBackendModule(backend);

        var contextModule = new InternalDelegationContextModule("test", backend);
        contextModule.Register(agent);

        Assert.IsNotType<Orange.Ams.Tools.IToolVisibilityContributor>(contextModule, exactMatch: false);
    }

    [Fact]
    public void ContextModule_Archive_RoundTrip_PreservesFields()
    {
        RegisterDebugDefinitions();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var backend = new InternalDelegationBackendModule("del-1", "DebugInternalDelegation", "DebugTargetRole");
        agent.RegisterBackendModule(backend);

        var original = new InternalDelegationContextModule("委托内容", backend);
        original.Register(agent);

        var json = original.Serialize();

        var restored = new InternalDelegationContextModule();
        restored.Deserialize(json);

        Assert.Equal("del-1", restored.StoredDelegationId);
        Assert.Equal("DebugInternalDelegation", restored.DelegationTypeId);
        Assert.Equal("委托内容", restored.FormattedDelegation);
        Assert.Null(restored.BackendModule);
    }

    // ═══════════════════════════════════════════
    //  ExecuteAsync 端到端测试
    // ═══════════════════════════════════════════

    [Fact]
    public async Task ExecuteAsync_FullFlow_RegistersContextAndReturnsReport()
    {
        RegisterDebugDefinitions();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var def = DelegationTypeRegistry.Get("DebugInternalDelegation")!;
        var (handle, backend) = agent.DelegationHandler!.CreateBackend(def, """{"task":"test"}""", null);

        var ibm = Assert.IsType<InternalDelegationBackendModule>(backend);
        Assert.Equal("DebugTargetRole", ibm.TargetRoleId);

        // 等待 ExecuteAsync 注册 contextModule
        var contextModule = await WaitForContextModuleAsync(agent);

        // 验证 ExecuteAsync 记录了原 RoleId + 标记 IsActive
        Assert.Equal("DebugOriginRole", ibm.OriginRoleId);
        Assert.True(ibm.IsActive);

        // 模拟目标 role 调 SubmitReport
        var ctx = new ToolCallContext("test-call", new Dictionary<string, object?>(), agent);
        var result = await DelegationTools.SubmitReport("Success", """{"result":"done"}""", null, ctx);
        Assert.Equal(ToolResultStatus.Success, result.Status);

        // 等待 ExecuteAsync 完成
        var report = await handle.ReportTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("Success", report.ReportTypeId);
        Assert.True(ibm.HasReport);
        Assert.False(ibm.IsActive);
        // contextModule 应被移除
        Assert.Null(agent.GetModule<InternalDelegationContextModule>());
    }

    [Fact]
    public async Task ExecuteAsync_Abort_SetsFailureReport()
    {
        RegisterDebugDefinitions();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var def = DelegationTypeRegistry.Get("DebugInternalDelegation")!;
        var (handle, backend) = agent.DelegationHandler!.CreateBackend(def, """{"task":"test"}""", null);

        await WaitForContextModuleAsync(agent);

        // 触发中断（S6 迁移，ForceStop/句柄 Stop 已废弃）：模块类委托中止经后端 Abort
        // （S6.1：Abort 语义保留，ReportTcs.SetResult(Failure) 快速解除 await）
        backend.BackendSystem?.Abort();

        var report = await handle.ReportTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Failure", report.ReportTypeId);

        var ibm = (InternalDelegationBackendModule)backend;
        Assert.False(ibm.IsActive);
    }

    // ═══════════════════════════════════════════
    //  SubmitReport 路由测试
    // ═══════════════════════════════════════════

    [Fact]
    public async Task SubmitReport_InternalDelegation_WritesReportAndTriggersTcs()
    {
        RegisterDebugDefinitions();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var def = DelegationTypeRegistry.Get("DebugInternalDelegation")!;
        var (handle, backend) = agent.DelegationHandler!.CreateBackend(def, """{"task":"test"}""", null);
        var contextModule = await WaitForContextModuleAsync(agent);

        var ctx = new ToolCallContext("call-1", new Dictionary<string, object?>(), agent);
        var result = await DelegationTools.SubmitReport("Success", """{"status":"success"}""", null, ctx);

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.True(backend.HasReport);
        Assert.Equal("Success", backend.ReportTypeId);

        // ReportTcs 应被触发
        Assert.True(((InternalDelegationBackendModule)backend).ReportTcs.Task.IsCompleted);

        // ExecuteAsync 应完成
        var report = await handle.ReportTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Success", report.ReportTypeId);
    }

    [Fact]
    public async Task SubmitReport_NoActiveDelegation_ReturnsError()
    {
        RegisterDebugDefinitions();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var ctx = new ToolCallContext("call-1", new Dictionary<string, object?>(), agent);
        var result = await DelegationTools.SubmitReport("Success", """{"result":"x"}""", null, ctx);

        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("无活跃委托", result.ErrorMessage ?? "");
    }

    // ═══════════════════════════════════════════
    //  通用 role 可见性测试
    // ═══════════════════════════════════════════

    [Fact]
    public void Visibility_DeleteHandler_RemovesCompressionRoleRecords()
    {
        RegisterDebugDefinitions();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var rppm = agent.GetModule<RecordPostProcessModule>()!;
        var currentRole = agent.Role!.RoleId; // "DebugOriginRole"

        // 构造 ParseResultEntry，AssistantRecord 的 OwnerRoleId = "ContextManagerRole"
        var parseEntry = new ParseResultEntry("build-comp");
        parseEntry.SetAssistantRecord(new AssistantRecord(
            "rec-comp", "上下文管理者 role 的内容", DateTime.UtcNow, null, "ContextManagerRole"));

        var operations = new ContextOperationContainer();
        operations.Add(new InjectOperation("conversation", parseEntry));

        var result = rppm.Build(operations, new BuildContext());

        // 应产生 RemoveOperation（通配屏蔽：CompressionRole record 仅 CompressionRole 可见）
        Assert.Contains(result.Operations, op => op is RemoveOperation);
    }

    [Fact]
    public void Visibility_DeleteHandler_PreservesCurrentRoleRecords()
    {
        RegisterDebugDefinitions();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var rppm = agent.GetModule<RecordPostProcessModule>()!;

        // 构造 ParseResultEntry，AssistantRecord 的 OwnerRoleId = 当前 role
        var parseEntry = new ParseResultEntry("build-current");
        parseEntry.SetAssistantRecord(new AssistantRecord(
            "rec-current", "当前 role 的内容", DateTime.UtcNow, null, "DebugOriginRole"));

        var operations = new ContextOperationContainer();
        operations.Add(new InjectOperation("conversation", parseEntry));

        var result = rppm.Build(operations, new BuildContext());

        // 不应产生 RemoveOperation（当前 role 的 record 保留）
        Assert.DoesNotContain(result.Operations, op => op is RemoveOperation);
    }

    [Fact]
    public void Visibility_DeleteHandler_PreservesUserInputRecords()
    {
        RegisterDebugDefinitions();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var rppm = agent.GetModule<RecordPostProcessModule>()!;

        // 构造 ParseResultEntry，AssistantRecord 的 OwnerRoleId = "UserInput"
        var parseEntry = new ParseResultEntry("build-user");
        parseEntry.SetAssistantRecord(new AssistantRecord(
            "rec-user", "用户输入内容", DateTime.UtcNow, null, "UserInput"));

        var operations = new ContextOperationContainer();
        operations.Add(new InjectOperation("conversation", parseEntry));

        var result = rppm.Build(operations, new BuildContext());

        // 不应产生 RemoveOperation（UserInput 对所有 role 可见）
        Assert.DoesNotContain(result.Operations, op => op is RemoveOperation);
    }

    // ═══════════════════════════════════════════
    //  归档/读档测试
    // ═══════════════════════════════════════════

    [Fact]
    public void RestoreAsync_Active_SetsIsActiveFalseAndCleansUp()
    {
        RegisterDebugDefinitions();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        // 模拟执行中状态：创建后端模块 + contextModule（不经过 CreateBackend / ExecuteAsync）
        var backend = new InternalDelegationBackendModule("del-restore", "DebugInternalDelegation", "DebugTargetRole");
        backend.OriginRoleId = "DebugOriginRole";
        backend.IsActive = true;
        backend.DelegationJson = """{"task":"test"}""";
        agent.RegisterBackendModule(backend);
        agent.ContextManager!.RegisterContributor(backend);

        var contextModule = new InternalDelegationContextModule("委托内容", backend);
        contextModule.Register(agent);
        agent.ContextManager!.RegisterContributor(contextModule);

        // 调用 RestoreAsync（模拟读档重建时的流程）
        var handle = new AgentHandle(backend.DelegationId, null);
        backend.SetHandle(handle);
        backend.BackendSystem!.RestoreAsync(handle);

        // 验证 RestoreAsync 效果
        Assert.False(backend.IsActive);
        Assert.Null(agent.GetModule<InternalDelegationContextModule>());
    }

    [Fact]
    public void Archive_RoundTrip_Completed_BackendStatePreserved()
    {
        RegisterDebugDefinitions();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        // 手动创建已完成的内部委托后端模块（HasReport=true, IsActive=false）
        var backend = new InternalDelegationBackendModule("del-done", "DebugInternalDelegation", "DebugTargetRole");
        backend.OriginRoleId = "DebugOriginRole";
        backend.IsActive = false;
        backend.DelegationJson = """{"task":"done"}""";
        backend.WriteReport("Success", """{"result":"completed"}""");
        agent.RegisterBackendModule(backend);
        agent.ContextManager!.RegisterContributor(backend);

        // 归档
        var archiveId = agent.Archive!.ArchiveSystem!.Archive(agent, ArchiveReason.ReportSubmitted);
        var store = agent.Archive!.Store;

        // 销毁原 agent（避免 BuildAgentFromArchive 时 Id 冲突）
        agent.Destroy();

        // 读档重建
        var data = store.Load(archiveId)!;
        var restoredAgent = ArchiveSystem.BuildAgentFromArchive(store, data, toolSourceAgent: null);

        var restoredBackend = restoredAgent.GetModules<InternalDelegationBackendModule>().FirstOrDefault();
        Assert.NotNull(restoredBackend);
        Assert.True(restoredBackend!.HasReport);
        Assert.False(restoredBackend.IsActive);
        Assert.Equal("Success", restoredBackend.ReportTypeId);

        restoredAgent.Destroy();
    }

    // ═══════════════════════════════════════════
    //  触发 tool 测试
    // ═══════════════════════════════════════════

    [Fact]
    public async Task RequestInternalDelegation_CreatesBackendAndSwitchesRole()
    {
        RegisterDebugDefinitions();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var ctx = new ToolCallContext("call-1",
            new Dictionary<string, object?>
            {
                ["delegationType"] = "DebugInternalDelegation",
                ["delegationJson"] = """{"task":"trigger test"}""",
            },
            agent);

        var result = InternalDelegationTriggerTools.RequestInternalDelegation(
            "DebugInternalDelegation", """{"task":"trigger test"}""", ctx);

        Assert.Equal(ToolResultStatus.Success, result.Status);

        // 后端模块应注册到 DelegationHandlerModule
        await WaitForContextModuleAsync(agent);

        var ibm = agent.GetModules<InternalDelegationBackendModule>().FirstOrDefault();
        Assert.NotNull(ibm);
        Assert.Equal("DebugTargetRole", ibm!.TargetRoleId);
        Assert.Equal("DebugOriginRole", ibm.OriginRoleId);
        Assert.True(ibm.IsActive);

        // R9：role 切换是工具执行的同步副作用——RequestInternalDelegation 后当前 role 已切到目标 role
        Assert.Equal("DebugTargetRole", agent.Role!.RoleId);

        // 清理：提交汇报让 ExecuteAsync 完成
        var reportCtx = new ToolCallContext("call-2", new Dictionary<string, object?>(), agent);
        await DelegationTools.SubmitReport("Success", """{"result":"done"}""", null, reportCtx);

        // 等待 ExecuteAsync 完成
        var handle = agent.DelegationHandler!.FindActiveInternalBackend("DebugTargetRole");
        // SubmitReport 后 HasReport=true，FindActiveInternalBackend 返回 null（!HasReport 筛选）
        // 用 handle 的 ReportTask 等待
    }
}
