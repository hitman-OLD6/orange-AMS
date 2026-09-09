using System.Text.Json;
using System.Text.Json.Nodes;

using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Definitions.BuiltIn;
using Orange.Ams.Modules;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 记忆系统测试——覆盖 MemoryFileService（双 index/读写/路径防护）、
/// MemoryModule（成对注入/可见性/归档引用）、MemoryTools（六工具/权限）、
/// CommitMemory 清理顺序。
/// </summary>
[Collection("ams-tests")]
public class MemoryTests
{
    private readonly TestTempDirFixture _fixture;

    public MemoryTests(TestTempDirFixture fixture)
    {
        _fixture = fixture;
    }

    // ═══════════════════════════════════════════
    //  辅助
    // ═══════════════════════════════════════════

    private static void EnsureDefinitionsRegistered()
    {
        if (RoleDefinitionRegistry.Get("ContextManagerRole") is null)
            RoleDefinitionRegistry.Register(ContextManagerRole.Definition);
        if (DelegationTypeRegistry.Get("ContextMaintenance") is null)
            DelegationTypeRegistry.Register(ContextMaintenanceDelegation.Definition);
    }

    private static Agent CreateAgent(RoleDefinition role, string workspaceRoot)
    {
        var manager = new AiServiceManager();
        var config = new ConfigModule();
        var cfg = new TestConfigBase("ConfigModule");
        cfg.SetWorkspaceRoot(workspaceRoot);
        config.SetAgentOverride("ConfigModule", cfg);

        var options = new AgentOptions(
            config,
            RoleModule.CreateFrom(role),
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

    /// <summary>建立活跃上下文维护上下文（ContextManagerRole 下）。</summary>
    private static void SetupActiveContextMaintenanceContext(Agent agent)
    {
        // 1. CompressionModule（IsActive=true）
        var cm = new CompressionModule { IsActive = true };
        cm.Register(agent);
        agent.ContextManager!.RegisterContributor(cm);

        // 2. 内部委托后端模块（TargetRoleId=ContextManagerRole + IsActive）
        var backend = new InternalDelegationBackendModule(
            Guid.NewGuid().ToString("N"), "ContextMaintenance", "ContextManagerRole")
        {
            IsActive = true,
        };
        agent.RegisterBackendModule(backend);

        // 3. InternalDelegationContextModule（持 BackendModule 引用）
        var contextModule = new InternalDelegationContextModule("委托内容", backend);
        contextModule.Register(agent);
        agent.ContextManager!.RegisterContributor(contextModule);
    }

    private static ToolCallContext CreateContext(Agent agent, string callId = "call-1")
        => new(callId, new Dictionary<string, object?>(), agent, layerId: null);

    // ═══════════════════════════════════════════
    //  MemoryFileService
    // ═══════════════════════════════════════════

    [Fact]
    public void MemoryFileService_EnsureMemoryRoot_懒创建双Index()
    {
        var ws = _fixture.CreateTempDir("mem");
        var svc = MemoryFileService.FromWorkspace(ws);

        svc.EnsureMemoryRoot();

        var root = Path.Combine(ws, ".ams", "memory");
        Assert.True(Directory.Exists(root));
        Assert.True(File.Exists(Path.Combine(root, "index.json")));
        Assert.True(File.Exists(Path.Combine(root, "index.md")));
    }

    [Fact]
    public void MemoryFileService_WriteLogMemory_建目录写json更新Index()
    {
        var ws = _fixture.CreateTempDir("mem");
        var svc = MemoryFileService.FromWorkspace(ws);

        svc.WriteLogMemory("mem-1", "标题", "需求", "实现", "过程", "结果");

        var dir = Path.Combine(ws, ".ams", "memory", "mem-1");
        Assert.True(Directory.Exists(dir));
        Assert.True(File.Exists(Path.Combine(dir, "mem-1.json")));

        // index.json 含条目
        var entries = svc.ReadIndexJson();
        Assert.Single(entries);
        var first = entries[0]!.AsObject();
        Assert.Equal("mem-1", first.GetNullableString("memoryId"));
        Assert.Equal("标题", first.GetNullableString("title"));

        // index.md 含标题行
        var md = svc.ReadIndexMd();
        Assert.Contains("标题", md);
    }

    [Fact]
    public void MemoryFileService_WriteWorkMemory_写md()
    {
        var ws = _fixture.CreateTempDir("mem");
        var svc = MemoryFileService.FromWorkspace(ws);
        svc.WriteLogMemory("mem-1", "标题", "需求", "实现", "过程", "结果");

        svc.WriteWorkMemory("mem-1", "# 工作记忆内容");

        var work = svc.ReadWorkMemory("mem-1");
        Assert.Equal("# 工作记忆内容", work);
    }

    [Fact]
    public void MemoryFileService_WriteWorkMemory_无日志目录_抛异常()
    {
        var ws = _fixture.CreateTempDir("mem");
        var svc = MemoryFileService.FromWorkspace(ws);

        Assert.Throws<InvalidOperationException>(() => svc.WriteWorkMemory("mem-x", "内容"));
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("..")]
    public void MemoryFileService_路径遍历防护(string memoryId)
    {
        var ws = _fixture.CreateTempDir("mem");
        var svc = MemoryFileService.FromWorkspace(ws);

        Assert.Throws<ArgumentException>(() => svc.ResolveMemoryDir(memoryId));
    }

    [Fact]
    public void MemoryFileService_ReadLogMemory_不存在返回null()
    {
        var ws = _fixture.CreateTempDir("mem");
        var svc = MemoryFileService.FromWorkspace(ws);

        Assert.Null(svc.ReadLogMemory("nope"));
        Assert.Null(svc.ReadWorkMemory("nope"));
    }

    // ═══════════════════════════════════════════
    //  MemoryModule
    // ═══════════════════════════════════════════

    private (string ws, MemoryFileService svc, MemoryModule module) CreateCommittedMemoryFixture(string prefix)
    {
        var ws = _fixture.CreateTempDir(prefix);
        var svc = MemoryFileService.FromWorkspace(ws);
        svc.WriteLogMemory("mem-1", "标题", "需求", "实现", "过程", "结果");
        svc.WriteWorkMemory("mem-1", "工作记忆全文");
        var module = new MemoryModule("mem-1", Path.Combine(ws, ".ams", "memory"), "标题");
        module.MarkCommitted();
        return (ws, svc, module);
    }

    [Fact]
    public void MemoryModule_Build_已提交_注入成对内容()
    {
        var (ws, _, module) = CreateCommittedMemoryFixture("memmod");
        var agent = CreateAgent(ContextManagerRole.Definition, ws);
        module.Register(agent);
        agent.ContextManager!.RegisterContributor(module);

        var operations = new ContextOperationContainer();
        var result = module.Build(operations, new BuildContext());

        var inject = result.Operations.OfType<InjectOperation>().FirstOrDefault();
        Assert.NotNull(inject);
        Assert.Equal("reference", inject!.Section);
        var text = inject.Entry.ToMessages().First().Fragments.First().Content;
        Assert.Contains("需求", text);
        Assert.Contains("工作记忆全文", text);
        Assert.Contains("[Memory", text);
    }

    [Fact]
    public void MemoryModule_Build_未提交_非管理者不可见()
    {
        var ws = _fixture.CreateTempDir("memmod");
        var svc = MemoryFileService.FromWorkspace(ws);
        svc.WriteLogMemory("mem-1", "标题", "需求", "实现", "过程", "结果");
        var module = new MemoryModule("mem-1", Path.Combine(ws, ".ams", "memory"), "标题"); // 未提交
        var agent = CreateAgent(GeneralBusinessRole.Definition, ws); // 非管理者
        module.Register(agent);
        agent.ContextManager!.RegisterContributor(module);

        var operations = new ContextOperationContainer();
        var result = module.Build(operations, new BuildContext());

        // 非管理者 + 未提交 -> 不注入
        Assert.Empty(result.Operations);
    }

    [Fact]
    public void MemoryModule_Build_未提交_管理者可见()
    {
        var ws = _fixture.CreateTempDir("memmod");
        var svc = MemoryFileService.FromWorkspace(ws);
        svc.WriteLogMemory("mem-1", "标题", "需求", "实现", "过程", "结果");
        var module = new MemoryModule("mem-1", Path.Combine(ws, ".ams", "memory"), "标题"); // 未提交
        var agent = CreateAgent(ContextManagerRole.Definition, ws); // 管理者
        module.Register(agent);
        agent.ContextManager!.RegisterContributor(module);

        var operations = new ContextOperationContainer();
        var result = module.Build(operations, new BuildContext());

        var inject = result.Operations.OfType<InjectOperation>().FirstOrDefault();
        Assert.NotNull(inject);
    }

    [Fact]
    public void MemoryModule_归档往返_只持久化引用()
    {
        var (ws, _, module) = CreateCommittedMemoryFixture("memmod");
        var agent = CreateAgent(ContextManagerRole.Definition, ws);
        module.Register(agent);

        var json = module.Serialize();

        // 反序列化
        var restored = new MemoryModule();
        restored.Deserialize(json);

        Assert.Equal("mem-1", restored.MemoryId);
        Assert.Equal(Path.Combine(ws, ".ams", "memory"), restored.MemoryRoot);
        Assert.Equal("标题", restored.Title);
        Assert.True(restored.IsCommitted);
        // 内容不序列化（磁盘为唯一权威）
        Assert.DoesNotContain("工作记忆全文", json.ToString());
    }

    // ═══════════════════════════════════════════
    //  MemoryTools
    // ═══════════════════════════════════════════

    [Fact]
    public void CreateLogMemory_非维护上下文_权限拒绝()
    {
        EnsureDefinitionsRegistered();
        var ws = _fixture.CreateTempDir("memtool");
        var agent = CreateAgent(GeneralBusinessRole.Definition, ws); // 非管理者 + 无活跃委托

        // 注册 CompressionModule 但无活跃上下文
        var cm = new CompressionModule();
        cm.Register(agent);

        var ctx = CreateContext(agent);
        var result = MemoryTools.CreateLogMemory("标题", "需求", "实现", "过程", "结果", ctx);

        Assert.Equal(ToolResultStatus.Error, result.Status);
    }

    [Fact]
    public void CreateLogMemory_维护上下文中_建模块写文件更新Index()
    {
        EnsureDefinitionsRegistered();
        var ws = _fixture.CreateTempDir("memtool");
        var agent = CreateAgent(ContextManagerRole.Definition, ws);
        SetupActiveContextMaintenanceContext(agent);

        var ctx = CreateContext(agent);
        var result = MemoryTools.CreateLogMemory("记忆标题", "需求", "实现", "过程", "结果", ctx);

        Assert.Equal(ToolResultStatus.Success, result.Status);

        // 记忆模块已创建注册（未提交）
        var module = agent.GetModules<MemoryModule>().FirstOrDefault();
        Assert.NotNull(module);
        Assert.False(module!.IsCommitted);

        // 文件已写入
        var svc = MemoryFileService.FromWorkspace(ws);
        var log = svc.ReadLogMemory(module.MemoryId);
        Assert.NotNull(log);
        Assert.Equal("记忆标题", log!.Title);
        Assert.Equal("需求", log.Requirement);
        Assert.Single(svc.ReadIndexJson());
    }

    [Fact]
    public void CreateMemoryAnchor_追加锚点区块_标记覆盖()
    {
        EnsureDefinitionsRegistered();
        var ws = _fixture.CreateTempDir("memtool");
        var agent = CreateAgent(ContextManagerRole.Definition, ws);
        SetupActiveContextMaintenanceContext(agent);

        // 先创建日志记忆
        var createCtx = CreateContext(agent, "c1");
        var createResult = MemoryTools.CreateLogMemory("标题", "需求", "实现", "过程", "结果", createCtx);
        Assert.Equal(ToolResultStatus.Success, createResult.Status);
        var module = agent.GetModules<MemoryModule>().First()!;

        // 添加对话条目（原 role 的 record）
        var conv = agent.Conversation!;
        var parseEntry = new ParseResultEntry("build-rec");
        parseEntry.SetAssistantRecord(new AssistantRecord(
            "rec-1", "任务记录一", DateTime.UtcNow, null, "DebugOriginRole"));
        conv.AddEntry(parseEntry);

        var anchorCtx = CreateContext(agent, "c2");
        var result = MemoryTools.CreateMemoryAnchor(module.MemoryId, new List<string> { "rec-1" }, "任务一概括", anchorCtx);

        Assert.Equal(ToolResultStatus.Success, result.Status);

        // 工作记忆含锚点区块
        var svc = MemoryFileService.FromWorkspace(ws);
        var anchors = svc.ReadMemoryAnchors(module.MemoryId);
        Assert.Single(anchors);
        Assert.Equal("任务一概括", anchors[0].Summary);
        Assert.Contains("rec-1", anchors[0].CoveredRecordIds);

        // 覆盖标记已记录
        Assert.True(svc.HasCoveredRecord(module.MemoryId, "rec-1"));
    }

    [Fact]
    public void CreateMemoryAnchor_重复覆盖同一记录_报错()
    {
        EnsureDefinitionsRegistered();
        var ws = _fixture.CreateTempDir("memtool");
        var agent = CreateAgent(ContextManagerRole.Definition, ws);
        SetupActiveContextMaintenanceContext(agent);

        var createCtx = CreateContext(agent, "c1");
        var createResult = MemoryTools.CreateLogMemory("标题", "需求", "实现", "过程", "结果", createCtx);
        Assert.Equal(ToolResultStatus.Success, createResult.Status);
        var module = agent.GetModules<MemoryModule>().First()!;

        var conv = agent.Conversation!;
        var parseEntry = new ParseResultEntry("build-rec");
        parseEntry.SetAssistantRecord(new AssistantRecord(
            "rec-1", "任务记录一", DateTime.UtcNow, null, "DebugOriginRole"));
        conv.AddEntry(parseEntry);

        var ctx1 = CreateContext(agent, "c2");
        Assert.Equal(ToolResultStatus.Success, MemoryTools.CreateMemoryAnchor(module.MemoryId, new List<string> { "rec-1" }, "概括一", ctx1).Status);

        var ctx2 = CreateContext(agent, "c3");
        var result = MemoryTools.CreateMemoryAnchor(module.MemoryId, new List<string> { "rec-1" }, "概括二", ctx2);
        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("已被记忆锚点覆盖", result.ErrorMessage);
    }

    [Fact]
    public void CreateMemoryAnchor_记录不存在_报错()
    {
        EnsureDefinitionsRegistered();
        var ws = _fixture.CreateTempDir("memtool");
        var agent = CreateAgent(ContextManagerRole.Definition, ws);
        SetupActiveContextMaintenanceContext(agent);

        var createCtx = CreateContext(agent, "c1");
        var createResult = MemoryTools.CreateLogMemory("标题", "需求", "实现", "过程", "结果", createCtx);
        Assert.Equal(ToolResultStatus.Success, createResult.Status);
        var module = agent.GetModules<MemoryModule>().First()!;

        var ctx = CreateContext(agent, "c2");
        var result = MemoryTools.CreateMemoryAnchor(module.MemoryId, new List<string> { "rec-nope" }, "概括", ctx);
        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("不存在或已被删除", result.ErrorMessage);
    }

    [Fact]
    public void DeleteMemoryAnchor_移除锚点_解除覆盖标记()
    {
        EnsureDefinitionsRegistered();
        var ws = _fixture.CreateTempDir("memtool");
        var agent = CreateAgent(ContextManagerRole.Definition, ws);
        SetupActiveContextMaintenanceContext(agent);

        var createCtx = CreateContext(agent, "c1");
        var createResult = MemoryTools.CreateLogMemory("标题", "需求", "实现", "过程", "结果", createCtx);
        Assert.Equal(ToolResultStatus.Success, createResult.Status);
        var module = agent.GetModules<MemoryModule>().First()!;

        var conv = agent.Conversation!;
        var parseEntry = new ParseResultEntry("build-rec");
        parseEntry.SetAssistantRecord(new AssistantRecord(
            "rec-1", "任务记录一", DateTime.UtcNow, null, "DebugOriginRole"));
        conv.AddEntry(parseEntry);

        var ctx1 = CreateContext(agent, "c2");
        var createResult2 = MemoryTools.CreateMemoryAnchor(module.MemoryId, new List<string> { "rec-1" }, "概括一", ctx1);
        Assert.Equal(ToolResultStatus.Success, createResult2.Status);
        var anchorId = JsonSerializer.Deserialize<JsonObject>(createResult2.ResultJson)!["anchorId"]!.GetValue<string>();

        // 删除锚点
        var ctx2 = CreateContext(agent, "c3");
        var result = MemoryTools.DeleteMemoryAnchor(module.MemoryId, anchorId, ctx2);
        Assert.Equal(ToolResultStatus.Success, result.Status);

        // 锚点已移除，覆盖标记解除（可再次覆盖）
        var svc = MemoryFileService.FromWorkspace(ws);
        Assert.Empty(svc.ReadMemoryAnchors(module.MemoryId));
        Assert.False(svc.HasCoveredRecord(module.MemoryId, "rec-1"));
        Assert.DoesNotContain("概括一", svc.ReadWorkMemory(module.MemoryId));
    }

    [Fact]
    public void CreateMemoryAnchor_已有压缩投影的记录_报错()
    {
        EnsureDefinitionsRegistered();
        var ws = _fixture.CreateTempDir("memtool");
        var agent = CreateAgent(ContextManagerRole.Definition, ws);
        SetupActiveContextMaintenanceContext(agent);

        var createCtx = CreateContext(agent, "c1");
        var createResult = MemoryTools.CreateLogMemory("标题", "需求", "实现", "过程", "结果", createCtx);
        Assert.Equal(ToolResultStatus.Success, createResult.Status);
        var module = agent.GetModules<MemoryModule>().First()!;

        // 添加对话条目 + 创建压缩投影（模拟阶段二压缩过的记录）
        var conv = agent.Conversation!;
        var parseEntry = new ParseResultEntry("build-rec");
        parseEntry.SetAssistantRecord(new AssistantRecord(
            "rec-1", "任务记录一", DateTime.UtcNow, null, "DebugOriginRole"));
        conv.AddEntry(parseEntry);
        var cm = agent.GetModules<CompressionModule>().First()!;
        cm.Upsert("rec-1", CompressionProjectionAction.ReplaceWithSummary, "摘要", null);

        var ctx = CreateContext(agent, "c2");
        var result = MemoryTools.CreateMemoryAnchor(module.MemoryId, new List<string> { "rec-1" }, "概括", ctx);
        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("已有压缩投影", result.ErrorMessage);
    }

    [Fact]
    public void ListMemories_读IndexMd()
    {
        EnsureDefinitionsRegistered();
        var ws = _fixture.CreateTempDir("memtool");
        // 预置一条记忆
        MemoryFileService.FromWorkspace(ws).WriteLogMemory("mem-1", "标题", "需求", "实现", "过程", "结果");

        var agent = CreateAgent(GeneralBusinessRole.Definition, ws); // 读工具全局
        var ctx = CreateContext(agent);
        var result = MemoryTools.ListMemories(ctx);

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("标题", result.ResultJson);
    }

    [Fact]
    public void ReadMemory_返回日志加工作记忆成对()
    {
        EnsureDefinitionsRegistered();
        var ws = _fixture.CreateTempDir("memtool");
        var svc = MemoryFileService.FromWorkspace(ws);
        svc.WriteLogMemory("mem-1", "标题", "需求", "实现", "过程", "结果");
        svc.WriteWorkMemory("mem-1", "工作记忆全文");

        var agent = CreateAgent(GeneralBusinessRole.Definition, ws);
        var ctx = CreateContext(agent);
        var result = MemoryTools.ReadMemory("mem-1", ctx);

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("需求", result.ResultJson);
        Assert.Contains("工作记忆全文", result.ResultJson);
    }

    [Fact]
    public void UnloadMemory_卸载模块_文件保留()
    {
        EnsureDefinitionsRegistered();
        var ws = _fixture.CreateTempDir("memtool");
        var svc = MemoryFileService.FromWorkspace(ws);
        svc.WriteLogMemory("mem-1", "标题", "需求", "实现", "过程", "结果");

        var agent = CreateAgent(GeneralBusinessRole.Definition, ws);
        var module = new MemoryModule("mem-1", Path.Combine(ws, ".ams", "memory"), "标题");
        module.Register(agent);
        agent.ContextManager!.RegisterContributor(module);

        var ctx = CreateContext(agent);
        var result = MemoryTools.UnloadMemory("mem-1", ctx);

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Null(agent.GetModules<MemoryModule>().FirstOrDefault());
        // 文件保留
        Assert.True(File.Exists(Path.Combine(ws, ".ams", "memory", "mem-1", "mem-1.json")));
    }

    // ═══════════════════════════════════════════
    //  CommitMemory
    // ═══════════════════════════════════════════

    [Fact]
    public void CommitMemory_物理删除锚点覆盖记录_静态化_清管理者记录_标记提交()
    {
        EnsureDefinitionsRegistered();
        var ws = _fixture.CreateTempDir("memtool");
        var agent = CreateAgent(ContextManagerRole.Definition, ws);
        SetupActiveContextMaintenanceContext(agent);

        // 建记忆模块
        var createCtx = CreateContext(agent, "c1");
        var createResult = MemoryTools.CreateLogMemory("标题", "需求", "实现", "过程", "结果", createCtx);
        Assert.Equal(ToolResultStatus.Success, createResult.Status);
        var module = agent.GetModules<MemoryModule>().First()!;

        // 添加对话条目（原 role 的 record + 管理者记录）
        var conv = agent.Conversation!;
        // 原 role 记录：被记忆锚点覆盖
        var parseEntry = new ParseResultEntry("build-rec");
        parseEntry.SetAssistantRecord(new AssistantRecord(
            "rec-covered", "被覆盖的原文", DateTime.UtcNow, null, "DebugOriginRole"));
        conv.AddEntry(parseEntry);

        // 管理者记录
        var mgrEntry = new ParseResultEntry("build-mgr");
        mgrEntry.SetAssistantRecord(new AssistantRecord(
            "rec-mgr", "管理者操作", DateTime.UtcNow, null, "ContextManagerRole"));
        conv.AddEntry(mgrEntry);

        // 生成记忆锚点覆盖 rec-covered
        var anchorCtx = CreateContext(agent, "c2");
        var anchorResult = MemoryTools.CreateMemoryAnchor(module.MemoryId, new List<string> { "rec-covered" }, "概括", anchorCtx);
        Assert.Equal(ToolResultStatus.Success, anchorResult.Status);

        var commitCtx = CreateContext(agent, "c3");
        var result = MemoryTools.CommitMemory(module.MemoryId, commitCtx);

        Assert.Equal(ToolResultStatus.Success, result.Status);

        // 1. 锚点覆盖的对话历史被物理删除
        var coveredRecord = conv.Entries
            .SelectMany(e => e.ToMessages())
            .FirstOrDefault(m => m.Fragments.FirstOrDefault()?.Content == "被覆盖的原文");
        Assert.Null(coveredRecord);

        // 2. 管理者记录被清除（RemoveEntriesByOwnerRoleId("ContextManagerRole")）
        var mgrRecord = conv.Entries
            .SelectMany(e => e.ToMessages())
            .FirstOrDefault(m => m.Fragments.FirstOrDefault()?.Content == "管理者操作");
        Assert.Null(mgrRecord);

        // 3. 已提交标记
        Assert.True(agent.GetModules<MemoryModule>().First()!.IsCommitted);

        // 4. 工作记忆静态化（覆盖记录元信息行剔除，摘要保留）
        var svc = MemoryFileService.FromWorkspace(ws);
        var work = svc.ReadWorkMemory(module.MemoryId);
        Assert.Contains("概括", work);
        Assert.DoesNotContain("[覆盖记录:", work);
        // 锚点列表已退化（不再可解析出锚点覆盖信息）
        Assert.Empty(svc.ReadMemoryAnchors(module.MemoryId));
    }
}
