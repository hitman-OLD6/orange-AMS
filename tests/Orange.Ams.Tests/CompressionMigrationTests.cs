using System.Text.Json.Nodes;

using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Definitions.BuiltIn;
using Orange.Ams.Handles;
using Orange.Ams.Modules;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 压缩功能迁移测试--验证 RecordPostProcessModule 路由重构 + CompressionModule 双行为 Build +
/// 权限校验 + 压缩请求工具 + SubmitReport 注销 + 归档往返。
/// </summary>
public class CompressionMigrationTests : IDisposable
{
    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    private static void EnsureDefinitionsRegistered()
    {
        // 独立哨兵（对齐 InternalDelegationBackendTests.RegisterDebugDefinitions）：不得用 DebugOriginRole 作
        // DebugTargetRole 的注册哨兵——跨类执行时其它测试可能只注册 DebugOriginRole（如 ReportContentStateTests），
        // 共享哨兵会漏注册 DebugTargetRole，导致 SwitchRole 抛异常。
        if (RoleDefinitionRegistry.Get("ContextManagerRole") is null)
            RoleDefinitionRegistry.Register(ContextManagerRole.Definition);
        if (RoleDefinitionRegistry.Get("DebugOriginRole") is null)
            RoleDefinitionRegistry.Register(DebugOriginRole.Definition);
        if (RoleDefinitionRegistry.Get("DebugTargetRole") is null)
            RoleDefinitionRegistry.Register(DebugTargetRole.Definition);
        if (DelegationTypeRegistry.Get("ContextMaintenance") is null)
            DelegationTypeRegistry.Register(ContextMaintenanceDelegation.Definition);
        if (DelegationTypeRegistry.Get("DebugInternalDelegation") is null)
            DelegationTypeRegistry.Register(DebugInternalDelegation.Definition);
    }

    private static (Agent agent, ToolRegistryModule toolRegistry) CreateAgent(RoleDefinition role)
    {
        var manager = new AiServiceManager();
        var toolRegistry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(toolRegistry.Register);
        scanner.ScanType(typeof(DelegationTools));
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
        var agent = AgentBuilder.Create(options);
        agent.AgentTask = new AgentTask(agent); // 测试环境注入 AT（句柄中心重构后依赖）
        return (agent, toolRegistry);
    }

    /// <summary>构造含一条 AssistantRecord 的 ParseResultEntry InjectOperation。</summary>
    private static ContextOperationContainer BuildConversationWithAssistant(string recordId, string content, string ownerRoleId)
    {
        var ar = new AssistantRecord(recordId, content, DateTime.UtcNow, ownerRoleId: ownerRoleId);
        var entry = new ParseResultEntry(Guid.NewGuid().ToString());
        entry.SetAssistantRecord(ar);
        return ContextOperationContainer.Inject("conversation", entry);
    }

    /// <summary>模拟 RecordPostProcessModule 处理后的操作容器（InjectOperation + ReplaceOperation with SingleMessageEntry）。</summary>
    private static ContextOperationContainer BuildConversationProcessed(string recordId, string content, string ownerRoleId)
    {
        var ar = new AssistantRecord(recordId, content, DateTime.UtcNow, ownerRoleId: ownerRoleId);
        var buildId = Guid.NewGuid().ToString();
        var entry = new ParseResultEntry(buildId);
        entry.SetAssistantRecord(ar);
        var ops = ContextOperationContainer.Inject("conversation", entry);
        // 模拟 RecordPostProcessModule：将 ParseResultEntry 替换为 SingleMessageEntry
        var sme = new SingleMessageEntry(buildId, ar.ToMessage());
        ops.Add(new ReplaceOperation("conversation", buildId, sme));
        return ops;
    }

    // ═══════════════════════════════════════════
    //  测试 1: RecordPostProcessModule_RoleRouting
    // ═══════════════════════════════════════════

    [Fact]
    public void RecordPostProcessModule_RoleRouting()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(ContextManagerRole.Definition);

        var rppm = agent.GetModule<RecordPostProcessModule>()!;

        // 注册 ContextManagerRole role handler：保留所有 record（测试用）
        var handlerCalled = false;
        rppm.RegisterRoleHandler("ContextManagerRole", (record, currentRole) =>
        {
            handlerCalled = true;
            return new[] { new SingleMessageEntry(Guid.NewGuid().ToString(), record.ToMessage()) };
        });

        // 构造 conversation 含一条 originRole 的 record
        var ops = BuildConversationWithAssistant("rec-1", "hello", "DebugOriginRole");

        var result = rppm.Build(ops, new BuildContext());

        // currentRole=ContextManagerRole，匹配 role handler -> handler 被调用
        Assert.True(handlerCalled);
        // 结果含 ReplaceOperation（handler 返回非空，保留 record）
        Assert.Contains(result.Operations, op => op is ReplaceOperation);
    }

    [Fact]
    public void RecordPostProcessModule_DefaultHandler_BlocksContextManagerRole()
    {
        EnsureDefinitionsRegistered();
        // 用 DebugOriginRole 作为当前 role
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var rppm = agent.GetModule<RecordPostProcessModule>()!;

        // 不注册任何 role handler -> 走 _defaultHandler
        // ContextManagerRole 的 record 在非 ContextManagerRole 视角下应被屏蔽
        var ops = BuildConversationWithAssistant("rec-1", "hello", "ContextManagerRole");

        var result = rppm.Build(ops, new BuildContext());

        // _defaultHandler 通配屏蔽 ContextManagerRole record -> RemoveOperation
        Assert.Contains(result.Operations, op => op is RemoveOperation);
    }

    [Fact]
    public void RecordPostProcessModule_DefaultHandler_PreservesOtherRoleRecords()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var rppm = agent.GetModule<RecordPostProcessModule>()!;

        // 非 ContextManagerRole 的其他 Role record 应保留（子 Agent 切换 Role 后仍可见）
        var ops = BuildConversationWithAssistant("rec-1", "hello", "SomeOtherRole");

        var result = rppm.Build(ops, new BuildContext());

        // _defaultHandler 保留非 ContextManagerRole record -> ReplaceOperation（非 RemoveOperation）
        Assert.Contains(result.Operations, op => op is ReplaceOperation);
        Assert.DoesNotContain(result.Operations, op => op is RemoveOperation);
    }

    [Fact]
    public void RecordPostProcessModule_DefaultHandler_PreservesCurrentRoleAndUserInput()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var rppm = agent.GetModule<RecordPostProcessModule>()!;

        // 构造 conversation 含一条当前 role 的 record -> 应保留
        var ops = BuildConversationWithAssistant("rec-1", "hello", "DebugOriginRole");

        var result = rppm.Build(ops, new BuildContext());

        // _defaultHandler 保留当前 role record -> ReplaceOperation
        Assert.Contains(result.Operations, op => op is ReplaceOperation);
    }

    // ═══════════════════════════════════════════
    //  测试 2: CompressionModule_Build_DualBehavior_ContextManagerRole
    // ═══════════════════════════════════════════

    [Fact]
    public void CompressionModule_Build_DualBehavior_ContextManagerRole_AppendsProjection()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(ContextManagerRole.Definition);

        var cm = new CompressionModule();
        cm.Register(agent);

        // 添加投影
        cm.Upsert("rec-1", CompressionProjectionAction.ReplaceWithSummary, "摘要内容", null);

        // 构造 conversation 含一条有投影的 record
        var ops = BuildConversationWithAssistant("rec-1", "原文", "DebugOriginRole");

        var result = cm.Build(ops, new BuildContext());

        // ContextManagerRole + IsActive=true -> 追加投影条目（InsertAfterOperation）
        var insertAfter = result.Operations.OfType<InsertAfterOperation>().FirstOrDefault();
        Assert.NotNull(insertAfter);
        // 追加条目含投影信息
        var sme = insertAfter!.Entry as SingleMessageEntry;
        Assert.NotNull(sme);
        var text = sme!.Message.Fragments.First().Content;
        Assert.Contains("projectionId", text);
        Assert.Contains("ReplaceWithSummary", text);
        Assert.Contains("摘要内容", text);
    }

    // ═══════════════════════════════════════════
    //  测试 3: CompressionModule_Build_DualBehavior_OriginalRole
    // ═══════════════════════════════════════════

    [Fact]
    public void CompressionModule_Build_DualBehavior_OriginalRole_AppliesProjection()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var cm = new CompressionModule();
        cm.Register(agent);

        // 添加 ReplaceWithSummary 投影
        cm.Upsert("rec-1", CompressionProjectionAction.ReplaceWithSummary, "替换摘要", null);

        // 模拟 RecordPostProcessModule 处理后的操作容器（SingleMessageEntry 替换 ParseResultEntry）
        var ops = BuildConversationProcessed("rec-1", "原文", "DebugOriginRole");

        var result = cm.Build(ops, new BuildContext());

        // 原 Role -> 应用投影：ReplaceOperation（条目级，替换 SingleMessageEntry）
        var replaceOps = result.Operations.OfType<ReplaceOperation>()
            .Where(r => r.Section == "conversation")
            .ToList();
        // 第一条 ReplaceOperation 来自模拟的 RecordPostProcessModule，第二条来自 CompressionModule
        Assert.True(replaceOps.Count >= 2);
        var projReplace = replaceOps.Last();
        var resultSme = projReplace.NewEntry as SingleMessageEntry;
        Assert.NotNull(resultSme);
        Assert.Contains("替换摘要", resultSme!.Message.Fragments.First().Content);
    }

    [Fact]
    public void CompressionModule_Build_DualBehavior_OriginalRole_RemoveRecord()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var cm = new CompressionModule();
        cm.Register(agent);

        // 添加 ReplaceWithEmpty 投影 -> 删除
        cm.Upsert("rec-1", CompressionProjectionAction.ReplaceWithEmpty, null, null);

        // 模拟 RecordPostProcessModule 处理后的操作容器
        var ops = BuildConversationProcessed("rec-1", "原文", "DebugOriginRole");

        var result = cm.Build(ops, new BuildContext());

        // ReplaceWithEmpty -> RemoveOperation（条目级，删除 SingleMessageEntry）
        var removeOp = result.Operations.OfType<RemoveOperation>()
            .Where(r => r.Section == "conversation")
            .FirstOrDefault();
        Assert.NotNull(removeOp);
    }

    // ═══════════════════════════════════════════
    //  测试 4: CompressionModule_is_active_Gate
    // ═══════════════════════════════════════════

    [Fact]
    public void CompressionModule_IsActive_Gate_ContextManagerRole()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(ContextManagerRole.Definition);

        var cm = new CompressionModule { IsActive = false };
        cm.Register(agent);

        cm.Upsert("rec-1", CompressionProjectionAction.ReplaceWithSummary, "摘要", null);

        var ops = BuildConversationWithAssistant("rec-1", "原文", "DebugOriginRole");

        var result = cm.Build(ops, new BuildContext());

        // IsActive=false + ContextManagerRole -> 弃权，无追加
        Assert.DoesNotContain(result.Operations, op => op is InsertAfterOperation);
    }

    [Fact]
    public void CompressionModule_NoProjections_OriginalRole_Abstains()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var cm = new CompressionModule();
        cm.Register(agent);

        // 无投影
        var ops = BuildConversationWithAssistant("rec-1", "原文", "DebugOriginRole");

        var result = cm.Build(ops, new BuildContext());

        // 无投影 -> 弃权，无操作追加
        Assert.Equal(ops, result);
    }

    // ═══════════════════════════════════════════
    //  测试 5: CompressionTools_PermissionCheck
    // ═══════════════════════════════════════════

    [Fact]
    public void CompressionModule_PermissionCheck_NoActiveDelegation_Throws()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(ContextManagerRole.Definition);

        var cm = new CompressionModule();
        cm.Register(agent);

        // 无 InternalDelegationContextModule -> 抛异常
        Assert.Throws<InvalidOperationException>(() => cm.RequireActiveContextMaintenanceContext());
    }

    [Fact]
    public void CompressionModule_PermissionCheck_WrongRole_Throws()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition); // 非 ContextManagerRole

        var cm = new CompressionModule();
        cm.Register(agent);

        // 即使有 context module（这里没有），Role 不对也抛异常
        Assert.Throws<InvalidOperationException>(() => cm.RequireActiveContextMaintenanceContext());
    }

    // ═══════════════════════════════════════════
    //  测试 6: RequestContextCompression_CreatesModuleAndRegistersHandler
    // ═══════════════════════════════════════════

    [Fact]
    public async Task RequestContextCompression_CreatesModuleAndRegistersHandler()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        var context = new ToolCallContext("test-call", new Dictionary<string, object?>(), agent, layerId: null);

        var result = ContextMaintenanceRequestTools.RequestContextMaintenance("上下文过长", "最近20条", context);

        Assert.Equal(ToolResultStatus.Success, result.Status);

        // 验证 CompressionModule 被创建注册
        var cm = agent.GetModule<CompressionModule>();
        Assert.NotNull(cm);

        // 等待 InternalDelegationContextModule 注册（ExecuteAsync 异步创建并注册）
        InternalDelegationContextModule? contextModule = null;
        for (var i = 0; i < 200; i++)
        {
            contextModule = agent.GetModule<InternalDelegationContextModule>();
            if (contextModule is not null) break;
            await Task.Delay(10);
        }
        Assert.NotNull(contextModule);
    }

    // ═══════════════════════════════════════════
    //  测试 7: SubmitReport_UnregisterCompressionHandler
    // ═══════════════════════════════════════════

    [Fact]
    public async Task SubmitReport_UnregisterCompressionHandler()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(DebugOriginRole.Definition);

        // 1. 发起压缩委托
        var reqContext = new ToolCallContext("req-call", new Dictionary<string, object?>(), agent, layerId: null);
        var reqResult = ContextMaintenanceRequestTools.RequestContextMaintenance("压缩", null, reqContext);
        Assert.Equal(ToolResultStatus.Success, reqResult.Status);

        // 2. 等待 InternalDelegationContextModule 注册（ExecuteAsync 异步）
        InternalDelegationContextModule? contextModule = null;
        for (var i = 0; i < 200; i++)
        {
            contextModule = agent.GetModule<InternalDelegationContextModule>();
            if (contextModule is not null) break;
            await Task.Delay(10);
        }
        Assert.NotNull(contextModule);

        // 3. 验证 role handler 已注册（CompressionModule 存在）
        Assert.NotNull(agent.GetModule<CompressionModule>());

        // 4. 模拟 ContextManagerRole 调用 SubmitReport
        // SubmitReport 需要 InternalDelegationContextModule 存在
        var reportJson = """{"summary":"done","createdProjectionCount":0,"updatedProjectionCount":0,"deletedProjectionCount":0,"preservedCriticalInfo":[],"warnings":[]}""";
        var reportContext = new ToolCallContext("report-call", new Dictionary<string, object?>(), agent, layerId: null);
        var reportResult = await DelegationTools.SubmitReport("CompressionResult", reportJson, null, reportContext);

        Assert.Equal(ToolResultStatus.Success, reportResult.Status);

        // 5. 验证 ContextManagerRole role handler 被注销
        // 注销后，ContextManagerRole 的 record 在 Build 时走 _defaultHandler（通配屏蔽 ContextManagerRole）
        // 由于 role 切换回 origin role，这里验证 handler 已从 _roleHandlers 移除
        // 间接验证：rppm.UnregisterRoleHandler 返回 false（已注销）
        var rppm = agent.GetModule<RecordPostProcessModule>()!;
        Assert.False(rppm.UnregisterRoleHandler("ContextManagerRole"));
    }

    // ═══════════════════════════════════════════
    //  测试 8: CompressionModule_Archive_RoundTrip
    // ═══════════════════════════════════════════

    [Fact]
    public void CompressionModule_Archive_RoundTrip()
    {
        EnsureDefinitionsRegistered();
        var (agent, _) = CreateAgent(ContextManagerRole.Definition);

        var original = new CompressionModule();
        original.Register(agent);

        // 添加投影数据
        original.Upsert("rec-1", CompressionProjectionAction.ReplaceWithSummary, "摘要1", null);
        original.Upsert("rec-2", CompressionProjectionAction.ReplaceWithEmpty, null, null);
        original.IsActive = false; // 不持久化，读档后应恢复 true

        // 序列化
        var json = original.Serialize();

        // 反序列化到新实例
        var restored = new CompressionModule();
        restored.Register(agent);
        restored.Deserialize(json);

        // 验证 projections 往返
        Assert.Equal(2, restored.Projections.Count);
        var p1 = restored.FindByRecordId("rec-1");
        Assert.NotNull(p1);
        Assert.Equal(CompressionProjectionAction.ReplaceWithSummary, p1!.Action);
        Assert.Equal("摘要1", p1.Content);
        var p2 = restored.FindByRecordId("rec-2");
        Assert.NotNull(p2);
        Assert.Equal(CompressionProjectionAction.ReplaceWithEmpty, p2!.Action);

        // IsActive 不持久化，读档默认 true
        Assert.True(restored.IsActive);
    }
}
