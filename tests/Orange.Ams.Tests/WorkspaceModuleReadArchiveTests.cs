using Orange.Ams;
using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Handles;
using Orange.Ams.Modules;
using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 工作区模块读档注册回归测试（工作区模块读档注册修复）：
/// 读档恢复的 agent 必须与新建 agent 一样按 role 声明注入工作区文档。
/// 根因：读档时 ConfigModule.ReadArchive 晚于 Agent 构造，构造内 ProjectMode 读不到 _configs →
/// 不注册 WorkspaceModule；且存档中的条目被 DeserializeModules 静默跳过。
/// 修复：提取 RegisterWorkspaceModuleIfEnabled，在 DeserializeModules 后（Remerge 前）补注册。
/// </summary>
public class WorkspaceModuleReadArchiveTests : IDisposable
{
    private readonly TestTempDirFixture _tempFixture = new();
    private readonly IArchiveStore _store = new InMemoryArchiveStore();

    public WorkspaceModuleReadArchiveTests()
    {
        // 读档时 RoleModule.ReadArchive 从 RoleDefinitionRegistry 恢复最新定义（声明表来源）
        if (RoleDefinitionRegistry.Get(GeneralBusinessRole.Definition.RoleId) is null)
            RoleDefinitionRegistry.Register(GeneralBusinessRole.Definition);
    }

    public void Dispose()
    {
        AgentRegistry.Clear();
        RoleDefinitionRegistry.Clear();
        _tempFixture.Dispose();
    }

    /// <summary>创建带 projectMode + workspaceRoot 配置的 agent（agent 级特例覆盖）。</summary>
    private static Agent CreateAgent(TestConfigBase config, IArchiveStore store)
    {
        var manager = new AiServiceManager();
        var conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();
        var configModule = new ConfigModule();
        configModule.SetAgentOverride("ConfigModule", config);

        var options = new AgentOptions(
            configModule,
            RoleModule.CreateFrom(GeneralBusinessRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),
            new ArchiveModule(store),
            new AgentFlowModule());

        var agent = AgentBuilder.Create(options);
        agent.AgentTask = new AgentTask(agent); // 句柄中心重构后依赖
        return agent;
    }

    private static TestConfigBase CreateConfig(string workspaceRoot, bool projectMode)
    {
        var cfg = new TestConfigBase("ConfigModule");
        cfg.SetWorkspaceRoot(workspaceRoot);
        cfg.SetValue("projectMode", projectMode);
        return cfg;
    }

    [Fact]
    public void 读档恢复_存档projectMode为true_工作区模块注册并按role声明注入()
    {
        var tempDir = _tempFixture.CreateTempDir();
        // 四个工作区文档全写（主 agent 表 = 全部四个）
        foreach (var name in WorkspaceModule.WorkspaceDocNames)
            File.WriteAllText(Path.Combine(tempDir, name + ".md"), $"{name} 内容-{name}");

        // 新建 agent：projectMode=true → 构造即注册（S1 回归）
        var agent = CreateAgent(CreateConfig(tempDir, projectMode: true), _store);
        Assert.Single(agent.GetModules<WorkspaceModule>());

        // 归档 → 销毁原 agent → 读档（真实场景：归档后销毁或读档前已销毁）
        agent.AgentTask!.StopAll();
        var archiveId = agent.Archive!.ArchiveSystem!.Archive(agent, ArchiveReason.ExternalRequest);
        Assert.False(string.IsNullOrEmpty(archiveId));
        agent.Destroy();
        var loaded = AgentBuilder.Load(archiveId!, _store);

        // 读档后工作区模块已注册（修复目标）
        var ws = Assert.Single(loaded.GetModules<WorkspaceModule>());

        // 子 agent 身份（IsMainAgent=false）→ 按子表 [RULE] 注入
        var operations = new ContextOperationContainer();
        var result = ws.Build(operations, new BuildContext());
        var injects = result.Operations.OfType<InjectOperation>().ToList();
        Assert.Contains(injects, op => op.Section == "workspace");
        var contents = string.Join("\n", injects.SelectMany(op => op.Entry.ToMessages())
            .SelectMany(m => m.Fragments.Select(f => f.Content)));
        Assert.Contains("RULE 内容-RULE", contents);
        Assert.DoesNotContain("USER 内容-USER", contents); // 子身份不注入主表文档

        // 主 agent 身份 → 按主表 [USER, PROJECT, COMMUNICATION, RULE] 注入
        loaded.IsMainAgent = true;
        var ops2 = new ContextOperationContainer();
        var result2 = ws.Build(ops2, new BuildContext());
        var injects2 = result2.Operations.OfType<InjectOperation>().ToList();
        var contents2 = string.Join("\n", injects2.SelectMany(op => op.Entry.ToMessages())
            .SelectMany(m => m.Fragments.Select(f => f.Content)));
        Assert.Contains("USER 内容-USER", contents2);
        Assert.Contains("PROJECT 内容-PROJECT", contents2);
        Assert.Contains("COMMUNICATION 内容-COMMUNICATION", contents2);
        Assert.Contains("RULE 内容-RULE", contents2);
    }

    [Fact]
    public void 读档恢复_存档projectMode为false_工作区模块不注册()
    {
        var tempDir = _tempFixture.CreateTempDir();

        // 新建 agent：projectMode=false → 构造不注册
        var agent = CreateAgent(CreateConfig(tempDir, projectMode: false), _store);
        Assert.Empty(agent.GetModules<WorkspaceModule>());

        agent.AgentTask!.StopAll();
        var archiveId = agent.Archive!.ArchiveSystem!.Archive(agent, ArchiveReason.ExternalRequest);
        Assert.False(string.IsNullOrEmpty(archiveId));
        agent.Destroy();
        var loaded = AgentBuilder.Load(archiveId!, _store);

        // 读档后仍不注册
        Assert.Empty(loaded.GetModules<WorkspaceModule>());
    }

    [Fact]
    public void 读档恢复_旧存档无projectMode键_工作区模块不注册()
    {
        var tempDir = _tempFixture.CreateTempDir();

        // 旧存档模拟：配置不含 projectMode 键（存档早于配置引入）
        var cfg = new TestConfigBase("ConfigModule");
        cfg.SetWorkspaceRoot(tempDir);
        var agent = CreateAgent(cfg, _store);
        Assert.Empty(agent.GetModules<WorkspaceModule>());

        agent.AgentTask!.StopAll();
        var archiveId = agent.Archive!.ArchiveSystem!.Archive(agent, ArchiveReason.ExternalRequest);
        agent.Destroy();
        var loaded = AgentBuilder.Load(archiveId!, _store);

        // 存档快照无 projectMode → 按 false 处理，不注册（Q1-a 边界裁定）
        Assert.Empty(loaded.GetModules<WorkspaceModule>());
    }
}
