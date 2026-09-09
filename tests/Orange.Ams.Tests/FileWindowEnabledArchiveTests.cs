using System.Text.Json.Nodes;

using Orange.Ams.AiService;
using Orange.Ams.Handles;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 文件窗口启用开关（FileWindowEnabled）归档往返测试（ADR 0042）。
/// 覆盖：bool 归档保留、读档从归档恢复（缺失键默认 false）、读档后冻结（不重拉配置）。
/// </summary>
[Collection("ams-tests")]
public class FileWindowEnabledArchiveTests
{
    [Fact]
    public void 归档往返_保留bool值()
    {
        var agent = CreateAgent(fileWindowEnabled: true);
        // 触发惰性冻结（首次可见性计算）
        var scanner = new ToolReflectionScanner(agent.ToolRegistry!.Register);
        scanner.ScanType(typeof(ReadFileTools));
        _ = agent.ToolRegistry.RegistrySystem!.GetVisibleTools();
        Assert.True(agent.ToolRegistry.FileWindowEnabled);

        var json = agent.ToolRegistry.Serialize();
        var restored = new ToolRegistryModule();
        restored.Deserialize(json);

        Assert.True(restored.FileWindowEnabled);
    }

    [Fact]
    public void 归档缺失键_默认false()
    {
        var registry = new ToolRegistryModule();
        registry.Deserialize(new JsonObject());
        Assert.False(registry.FileWindowEnabled);
    }

    [Fact]
    public void 读档恢复后_冻结_不随配置重拉()
    {
        var agent = CreateAgent(fileWindowEnabled: true);
        var scanner = new ToolReflectionScanner(agent.ToolRegistry!.Register);
        scanner.ScanType(typeof(ReadFileTools));
        _ = agent.ToolRegistry.RegistrySystem!.GetVisibleTools();

        var json = agent.ToolRegistry.Serialize();
        var restored = new ToolRegistryModule();
        restored.Deserialize(json);

        // 恢复后的 bool 已冻结：EnsureFileWindowEnabled 为 no-op（即使无配置可拉）
        Assert.True(restored.FileWindowEnabled);
        Assert.True(agent.ToolRegistry.FileWindowEnabled);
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
