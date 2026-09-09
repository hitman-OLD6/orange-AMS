using System.Text.Json;

using Orange.Ams.AiService;
using Orange.Ams.Handles;
using Orange.Ams.Skills;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// Skill 直接加载工具测试——ReadSkill 扩展：读取 skills 目录内辅助文件（reference.md / 脚本等），
/// 一次性注入 SkillModule；防路径穿越拒绝；CloseSkill 可关闭辅助文件窗口。
/// </summary>
[Collection("ams-tests")]
public class SkillToolsTests
{
    private readonly TestTempDirFixture _fixture;

    public SkillToolsTests(TestTempDirFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ReadSkill_辅助文件_注入SkillModule()
    {
        var root = NewRoot();
        try
        {
            var agent = CreateAgentWithFileWindow(root);
            var context = NewContext(agent);
            var dir = Path.Combine(root, ".ams", "skills", "git-workflow");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "reference.md"), "辅助文档正文内容");

            var result = await SkillTools.ReadSkill("git-workflow/reference", context);
            Assert.Contains("\"success\":true", Serialize(result));

            var module = agent.GetModules<SkillModule>().First(m => m.SkillId == "git-workflow/reference");
            Assert.Contains("辅助文档正文内容", module.CachedContent);
            Assert.Contains("git-workflow/reference.md", module.SkillName);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task ReadSkill_辅助文件_含扩展名脚本()
    {
        var root = NewRoot();
        try
        {
            var agent = CreateAgentWithFileWindow(root);
            var context = NewContext(agent);
            var dir = Path.Combine(root, ".ams", "skills", "git-workflow", "scripts");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "verify.py"), "print('verify')");

            var result = await SkillTools.ReadSkill("git-workflow/scripts/verify.py", context);
            Assert.Contains("\"success\":true", Serialize(result));

            var module = agent.GetModules<SkillModule>().First(m => m.SkillId == "git-workflow/scripts/verify.py");
            Assert.Contains("print('verify')", module.CachedContent);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task ReadSkill_未注册平铺md_盘上探测()
    {
        var root = NewRoot();
        try
        {
            var agent = CreateAgentWithFileWindow(root);
            var context = NewContext(agent);
            var skillsDir = Path.Combine(root, ".ams", "skills");
            Directory.CreateDirectory(skillsDir);
            File.WriteAllText(Path.Combine(skillsDir, "standalone.md"), "独立正文");

            var result = await SkillTools.ReadSkill("standalone", context);
            Assert.Contains("\"success\":true", Serialize(result));

            var module = agent.GetModules<SkillModule>().First(m => m.SkillId == "standalone");
            Assert.Contains("独立正文", module.CachedContent);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task ReadSkill_防穿越_拒绝()
    {
        var root = NewRoot();
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(root);
            var context = NewContext(agent);

            var result = await SkillTools.ReadSkill("../../outside", context);
            Assert.IsType<ToolResult>(result);
            Assert.Equal(ToolResultStatus.Error, ((ToolResult)result).Status);
            Assert.Contains("Skill 不存在", ((ToolResult)result).ErrorMessage ?? "");
            Assert.Empty(agent.GetModules<SkillModule>());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task CloseSkill_辅助文件窗口_可关闭()
    {
        var root = NewRoot();
        try
        {
            var agent = CreateAgentWithFileWindow(root);
            var context = NewContext(agent);
            var dir = Path.Combine(root, ".ams", "skills", "git-workflow");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "reference.md"), "辅助文档正文内容");

            await SkillTools.ReadSkill("git-workflow/reference", context);
            Assert.Single(agent.GetModules<SkillModule>());

            var close = SkillTools.CloseSkill("git-workflow/reference", context);
            Assert.Contains("\"success\":true", Serialize(close));
            Assert.Empty(agent.GetModules<SkillModule>());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    // ── 辅助 ──

    private string NewRoot()
        => _fixture.CreateTempDir("ams-skilltools");

    private static void DeleteRoot(string root)
    {
        // 临时目录由 TestTempDirFixture 集合结束统一清理
    }

    private static ToolCallContext NewContext(Agent agent)
        => new("call-1", new Dictionary<string, object?>(), agent);

    private static string Serialize(object result)
        => JsonSerializer.Serialize(result);

    /// <summary>
    /// 创建 enableFileWindow=true 的 Agent 并冻结 bool（ADR 0042 窗口模式）。
    /// 本测试类验证窗口模式（SkillModule 注入）行为；直接返回模式由 SkillReadDiversionTests 覆盖。
    /// </summary>
    private static Agent CreateAgentWithFileWindow(string workspaceRoot)
    {
        var manager = new AiServiceManager();
        var conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();
        var config = new ConfigModule();
        var cfg = new TestConfigBase("ConfigModule");
        cfg.SetValue("workspaceRoot", workspaceRoot);
        cfg.SetValue("enableFileWindow", true);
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
        _ = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools(); // 触发惰性冻结（bool=true，窗口模式）
        return agent;
    }
}
