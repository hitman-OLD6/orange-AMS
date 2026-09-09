using Orange.Ams.AiService;
using Orange.Ams.Handles;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 文件窗口启用开关（enableFileWindow）的可见性二选一 + 惰性冻结测试（ADR 0042）。
/// GeneralBusinessRole 声明双阅读包（file-window + file-read），bool 决定启用哪个、排除哪个。
/// </summary>
[Collection("ams-tests")]
public class FileWindowVisibilityTests
{
    [Fact]
    public void 文件窗口启用_窗口工具可见_直接阅读不可见()
    {
        var agent = CreateAgent(fileWindowEnabled: true);
        RegisterReadTools(agent);

        var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();
        var names = visible.Select(t => t.Name).ToHashSet();

        Assert.Contains("file-window_OpenFileWindow", names);
        Assert.Contains("file-window_AdjustFileWindow", names);
        Assert.Contains("file-window_CloseFileWindow", names);
        Assert.DoesNotContain("file-read_ReadFile", names);
    }

    [Fact]
    public void 文件窗口禁用_直接阅读可见_窗口不可见()
    {
        var agent = CreateAgent(fileWindowEnabled: false);
        RegisterReadTools(agent);

        var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();
        var names = visible.Select(t => t.Name).ToHashSet();

        Assert.Contains("file-read_ReadFile", names);
        Assert.DoesNotContain("file-window_OpenFileWindow", names);
        Assert.DoesNotContain("file-window_AdjustFileWindow", names);
        Assert.DoesNotContain("file-window_CloseFileWindow", names);
    }

    [Fact]
    public void 惰性冻结_配置变更后可见集不变()
    {
        var agent = CreateAgent(fileWindowEnabled: true);
        RegisterReadTools(agent);

        // 首次可见性计算：惰性冻结 bool（true → 窗口可见）
        var first = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools().Select(t => t.Name).ToHashSet();
        Assert.Contains("file-window_OpenFileWindow", first);
        Assert.True(agent.ToolRegistry.FileWindowEnabled);

        // 模拟配置变更（enableFileWindow=false）+ Remerge + 缓存失效（Role 切换级事件）
        var cfg = new TestConfigBase("ConfigModule");
        cfg.SetValue("enableFileWindow", false);
        agent.Config!.SetAgentOverride("ConfigModule", cfg);
        agent.Config.ConfigSystem!.Remerge();
        agent.ToolRegistry.RegistrySystem!.InvalidateVisibleToolsCache();

        // 冻结语义：bool 不重新拉取，可见集仍为窗口（tools 数组在 agent 生命周期内稳定，缓存命中率）
        var after = agent.ToolRegistry.RegistrySystem.GetVisibleTools().Select(t => t.Name).ToHashSet();
        Assert.True(agent.ToolRegistry.FileWindowEnabled);
        Assert.Contains("file-window_OpenFileWindow", after);
        Assert.DoesNotContain("file-read_ReadFile", after);
    }

    private static void RegisterReadTools(Agent agent)
    {
        // 清空包元数据避免跨测试污染，包名解析回退 EngineToolCatalog（反射扫描实际工具类）
        ToolPackageRegistry.Clear();
        var scanner = new ToolReflectionScanner(agent.ToolRegistry!.Register);
        scanner.ScanType(typeof(FileReadTools)); // file-window 包（窗口三工具）
        scanner.ScanType(typeof(ReadFileTools)); // file-read 包（直接阅读）
    }

    private static Agent CreateAgent(bool fileWindowEnabled)
    {
        var manager = new AiServiceManager();
        var conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();
        var config = new ConfigModule();
        var cfg = new TestConfigBase("ConfigModule");
        cfg.SetValue("enableFileWindow", fileWindowEnabled);
        config.SetAgentOverride("ConfigModule", cfg);

        var options = new AgentOptions(
            config,
            RoleModule.CreateFrom(GeneralBusinessRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),
            new ArchiveModule(TestAgentFactory.TestStore),
            new AgentFlowModule());

        var agent = AgentBuilder.Create(options);
        agent.AgentTask = new AgentTask(agent);
        return agent;
    }
}
