using System.Text.Json;
using System.Text.Json.Nodes;

using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Handles;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// workspace-doc 窗口工具按文件窗口启用开关分流测试（ADR 0042）。
/// bool=false 时 OpenWorkspaceDoc 直接返回文档全文（不创建 FileWindowModule）、CloseWorkspaceDocWindows no-op。
/// </summary>
[Collection("ams-tests")]
public class WorkspaceDocDiversionTests : IDisposable
{
    private readonly string _tempDir;

    public WorkspaceDocDiversionTests(TestTempDirFixture fixture)
    {
        _tempDir = fixture.CreateTempDir("ams-wdd");
    }

    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    [Fact]
    public void 窗口禁用_OpenWorkspaceDoc_直接返回全文_不创建窗口()
    {
        File.WriteAllText(Path.Combine(_tempDir, "USER.md"), "user content\nsecond line");
        var agent = CreateAgent(fileWindowEnabled: false);
        FreezeFileWindow(agent);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);

        var result = WorkspaceDocTools.OpenWorkspaceDoc("USER", context: context);
        var node = JsonSerializer.SerializeToNode(result) as JsonObject;

        Assert.NotNull(node);
        Assert.Equal("user content\nsecond line", node!["content"]?.GetValue<string>());
        Assert.Equal(2, node["totalLines"]?.GetValue<int>());
        Assert.Empty(agent.GetModules<FileWindowModule>()); // 未创建窗口
    }

    [Fact]
    public void 窗口启用_OpenWorkspaceDoc_创建窗口()
    {
        File.WriteAllText(Path.Combine(_tempDir, "USER.md"), "user content");
        var agent = CreateAgent(fileWindowEnabled: true);
        FreezeFileWindow(agent);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);

        WorkspaceDocTools.OpenWorkspaceDoc("USER", context: context);

        Assert.Single(agent.GetModules<FileWindowModule>());
    }

    [Fact]
    public void 窗口禁用_CloseWorkspaceDocWindows_noop()
    {
        File.WriteAllText(Path.Combine(_tempDir, "USER.md"), "x");
        var agent = CreateAgent(fileWindowEnabled: false);
        FreezeFileWindow(agent);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);

        var result = WorkspaceDocTools.CloseWorkspaceDocWindows(context: context);
        var node = JsonSerializer.SerializeToNode(result) as JsonObject;

        Assert.NotNull(node);
        Assert.Empty(node!["closed"]?.AsArray() ?? new JsonArray());
    }

    /// <summary>触发惰性冻结（生产流程中首次上下文构建先于任何工具调用，此处模拟）。</summary>
    private static void FreezeFileWindow(Agent agent)
        => _ = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();

    private Agent CreateAgent(bool fileWindowEnabled)
    {
        var manager = new AiServiceManager();
        var conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();
        var config = new ConfigModule();
        var cfg = new TestConfigBase("ConfigModule");
        cfg.SetValue("workspaceRoot", _tempDir);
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
