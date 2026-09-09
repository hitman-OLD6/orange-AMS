using System.Text.Json;
using System.Text.Json.Nodes;

using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Handles;
using Orange.Ams.Skills;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// ReadSkill 按文件窗口启用开关分流测试（ADR 0042）：
/// bool=false（默认）直接返回 skill 内容到 tool result（不创建 SkillModule）；
/// bool=true 走 SkillModule 顶部注入（reference section）。
/// </summary>
[Collection("ams-tests")]
public class SkillReadDiversionTests : IDisposable
{
    private readonly string _tempDir;
    private const string SkillId = "gw";

    public SkillReadDiversionTests(TestTempDirFixture fixture)
    {
        _tempDir = fixture.CreateTempDir("ams-srd");
    }

    public void Dispose()
    {
        SkillRegistry.Unregister(SkillId);
        AgentRegistry.Clear();
    }

    [Fact]
    public async Task 窗口禁用_ReadSkill_直接返回内容_不创建模块()
    {
        var (agent, skillId) = SetupSkill(fileWindowEnabled: false);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);

        var result = await SkillTools.ReadSkill(skillId, context);
        var node = JsonSerializer.SerializeToNode(result) as JsonObject;

        Assert.NotNull(node);
        Assert.Equal(skillId, node!["skillId"]?.GetValue<string>());
        Assert.Equal("# Git 工作流\n步骤1", node["content"]?.GetValue<string>());
        Assert.Empty(agent.GetModules<SkillModule>()); // 未创建模块
    }

    [Fact]
    public async Task 窗口启用_ReadSkill_创建模块_顶部注入()
    {
        var (agent, skillId) = SetupSkill(fileWindowEnabled: true);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);

        await SkillTools.ReadSkill(skillId, context);

        var module = Assert.Single(agent.GetModules<SkillModule>());
        Assert.Equal(skillId, module.SkillId);
        Assert.Contains("Git 工作流", module.CachedContent);
    }

    /// <summary>注册一个文件型 skill（带 front matter）+ 创建指定文件窗口开关的 Agent。</summary>
    private (Agent Agent, string SkillId) SetupSkill(bool fileWindowEnabled)
    {
        var skillsDir = Path.Combine(_tempDir, ".ams", "skills", "gw");
        Directory.CreateDirectory(skillsDir);
        var skillFile = Path.Combine(skillsDir, "SKILL.md");
        File.WriteAllText(skillFile, "---\nname: git-workflow\ndescription: git 工作流\n---\n# Git 工作流\n步骤1");
        SkillRegistry.Register(new FileSkillEntry(SkillId, "Git Workflow", "git 工作流", skillFile));

        var agent = CreateAgent(fileWindowEnabled);
        FreezeFileWindow(agent); // 触发惰性冻结（bool 在首次可见性计算时拉取）
        return (agent, SkillId);
    }

    /// <summary>触发惰性冻结（生产流程中首次上下文构建先于任何工具调用，此处模拟）。</summary>
    private static void FreezeFileWindow(Agent agent)
        => _ = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();

    private static Agent CreateAgent(bool fileWindowEnabled)
    {
        var manager = new AiServiceManager();
        var conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();
        var config = new ConfigModule();
        var cfg = new TestConfigBase("ConfigModule");
        cfg.SetValue("workspaceRoot", Path.GetTempPath());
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
