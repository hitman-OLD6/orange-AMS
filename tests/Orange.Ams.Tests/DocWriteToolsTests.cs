using System.Text;

using Orange.Ams;
using Orange.Ams.AiService;
using Orange.Ams.Handles;
using Orange.Ams.Modules;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;
using Xunit;

using TestConfigBase = Orange.Ams.Tests.TestHelpers.TestConfigBase;

namespace Orange.Ams.Tests;

/// <summary>
/// doc-write 工具包测试：路径校验矩阵 + WriteDoc/ReplaceInDoc 行为 + 可见性（主 agent 专用）。
/// </summary>
public class DocWriteToolsTests
{
    private static string CreateTempWorkspace()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ams-docwrite-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>创建含 DocWriteTools 工具注册的测试 agent + 临时工作区。</summary>
    private static (Agent Agent, string Workspace) CreateScaffold()
    {
        var ws = CreateTempWorkspace();

        var toolRegistry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(toolRegistry.Register);
        scanner.ScanType(typeof(DocWriteTools));

        var config = new ConfigModule();
        var configBase = new TestConfigBase("ConfigModule");
        configBase.SetWorkspaceRoot(ws);
        config.SetAgentOverride("ConfigModule", configBase);

        var options = new AgentOptions(
            config,
            RoleModule.CreateFrom(GeneralBusinessRole.Definition),
            new InstructionModule(),
            new ContextManagerModule(),
            new ConversationModule(),
            new AiServiceModule(new AiServiceManager()),
            toolRegistry,
            new DelegationHandlerModule(),
            new ArchiveModule(TestAgentFactory.TestStore),
            new AgentFlowModule());

        var agent = AgentBuilder.Create(options);
        agent.AgentTask = new AgentTask(agent);
        return (agent, ws);
    }

    private static void Cleanup(string ws)
    {
        try { Directory.Delete(ws, recursive: true); } catch { }
    }

    // ═══════════════════════════════════════════
    //  1. 路径校验矩阵
    // ═══════════════════════════════════════════

    [Theory]
    [InlineData(".ams/context/grill-mode/CONTEXT.md", true)]
    [InlineData(".ams-docs/abc/需求文档.md", true)]
    [InlineData("docs/a/b.md", true)]
    [InlineData("README.md", true)]
    [InlineData("notes.txt", true)]
    [InlineData("docs/note.txt", true)]
    [InlineData("src/foo.md", false)]
    [InlineData(".ams/archives/x.md", false)]
    [InlineData(".ams/skills/x.md", false)]
    [InlineData("USER.md", false)]
    [InlineData("PROJECT.md", false)]
    [InlineData("COMMUNICATION.md", false)]
    [InlineData("RULE.md", false)]
    [InlineData("foo.cs", false)]
    [InlineData("docs/a.docx", false)]
    public void RequireInsideDocArea_校验路径矩阵(string relativePath, bool expectedAllowed)
    {
        var ws = CreateTempWorkspace();
        try
        {
            var resolved = Path.GetFullPath(Path.Combine(ws, relativePath));
            if (expectedAllowed)
            {
                ToolHelpers.RequireInsideDocArea(ws, resolved, relativePath);
            }
            else
            {
                Assert.ThrowsAny<Exception>(() => ToolHelpers.RequireInsideDocArea(ws, resolved, relativePath));
            }
        }
        finally
        {
            Cleanup(ws);
        }
    }

    // ═══════════════════════════════════════════
    //  2. WriteDoc / ReplaceInDoc 行为
    // ═══════════════════════════════════════════

    [Fact]
    public void WriteDoc_创建文档_成功()
    {
        var (agent, ws) = CreateScaffold();
        try
        {
            var context = new ToolCallContext("call-w1", new Dictionary<string, object?>(), agent);
            var result = DocWriteTools.WriteDoc("docs/note.md", "hello", context);

            Assert.IsNotType<ToolResult>(result);
            Assert.Equal("hello", File.ReadAllText(Path.Combine(ws, "docs", "note.md"), Encoding.UTF8));
        }
        finally { Cleanup(ws); }
    }

    [Fact]
    public void WriteDoc_写CONTEXT路径_成功()
    {
        var (agent, ws) = CreateScaffold();
        try
        {
            var context = new ToolCallContext("call-w2", new Dictionary<string, object?>(), agent);
            var result = DocWriteTools.WriteDoc(".ams/context/grill-mode/CONTEXT.md", "# Context", context);

            Assert.IsNotType<ToolResult>(result);
            Assert.True(File.Exists(Path.Combine(ws, ".ams", "context", "grill-mode", "CONTEXT.md")));
        }
        finally { Cleanup(ws); }
    }

    [Fact]
    public void WriteDoc_非法路径_返回错误()
    {
        var (agent, ws) = CreateScaffold();
        try
        {
            var context = new ToolCallContext("call-w3", new Dictionary<string, object?>(), agent);
            var result = DocWriteTools.WriteDoc("src/foo.md", "x", context);

            var tr = Assert.IsType<ToolResult>(result);
            Assert.Equal(ToolResultStatus.Error, tr.Status);
        }
        finally { Cleanup(ws); }
    }

    [Fact]
    public void WriteDoc_四文档_拒绝()
    {
        var (agent, ws) = CreateScaffold();
        try
        {
            var context = new ToolCallContext("call-w4", new Dictionary<string, object?>(), agent);
            var result = DocWriteTools.WriteDoc("USER.md", "x", context);

            var tr = Assert.IsType<ToolResult>(result);
            Assert.Equal(ToolResultStatus.Error, tr.Status);
        }
        finally { Cleanup(ws); }
    }

    [Fact]
    public void WriteDoc_非法后缀_拒绝()
    {
        var (agent, ws) = CreateScaffold();
        try
        {
            var context = new ToolCallContext("call-w5", new Dictionary<string, object?>(), agent);
            var result = DocWriteTools.WriteDoc("docs/a.docx", "x", context);

            var tr = Assert.IsType<ToolResult>(result);
            Assert.Equal(ToolResultStatus.Error, tr.Status);
        }
        finally { Cleanup(ws); }
    }

    [Fact]
    public void ReplaceInDoc_唯一匹配替换_成功()
    {
        var (agent, ws) = CreateScaffold();
        try
        {
            Directory.CreateDirectory(Path.Combine(ws, "docs"));
            File.WriteAllText(Path.Combine(ws, "docs", "a.md"), "hello world", new UTF8Encoding(false));
            var context = new ToolCallContext("call-r1", new Dictionary<string, object?>(), agent);
            var result = DocWriteTools.ReplaceInDoc("docs/a.md", "hello", "hi", context);

            Assert.IsNotType<ToolResult>(result);
            Assert.Equal("hi world", File.ReadAllText(Path.Combine(ws, "docs", "a.md"), Encoding.UTF8));
        }
        finally { Cleanup(ws); }
    }

    [Fact]
    public void ReplaceInDoc_非唯一匹配_报错()
    {
        var (agent, ws) = CreateScaffold();
        try
        {
            Directory.CreateDirectory(Path.Combine(ws, "docs"));
            File.WriteAllText(Path.Combine(ws, "docs", "a.md"), "a a a", new UTF8Encoding(false));
            var context = new ToolCallContext("call-r2", new Dictionary<string, object?>(), agent);
            var result = DocWriteTools.ReplaceInDoc("docs/a.md", "a", "b", context);

            var tr = Assert.IsType<ToolResult>(result);
            Assert.Equal(ToolResultStatus.Error, tr.Status);
        }
        finally { Cleanup(ws); }
    }

    // ═══════════════════════════════════════════
    //  3. 可见性（主 agent 专用）
    // ═══════════════════════════════════════════

    [Fact]
    public void DocWriteVisibilityContributor_返回两个工具名()
    {
        var contributor = new DocWriteVisibilityContributor();
        var tools = contributor.GetVisibleTools();

        Assert.Contains("doc-write_WriteDoc", tools);
        Assert.Contains("doc-write_ReplaceInDoc", tools);
    }

    [Fact]
    public void 可见性_注册贡献者_主agent可见()
    {
        var (agent, ws) = CreateScaffold();
        try
        {
            agent.IsMainAgent = true;
            agent.ToolRegistry!.RegisterVisibilityContributor(new DocWriteVisibilityContributor());

            var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();
            Assert.Contains(visible, t => t.Name == "doc-write_WriteDoc");
            Assert.Contains(visible, t => t.Name == "doc-write_ReplaceInDoc");
        }
        finally { Cleanup(ws); }
    }

    [Fact]
    public void 可见性_不注册贡献者_不可见()
    {
        var (agent, ws) = CreateScaffold();
        try
        {
            var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();
            Assert.DoesNotContain(visible, t => t.Name == "doc-write_WriteDoc");
            Assert.DoesNotContain(visible, t => t.Name == "doc-write_ReplaceInDoc");
        }
        finally { Cleanup(ws); }
    }

    [Fact]
    public void 可见性_Role切换后_贡献者仍生效()
    {
        var (agent, ws) = CreateScaffold();
        try
        {
            agent.IsMainAgent = true;
            agent.ToolRegistry!.RegisterVisibilityContributor(new DocWriteVisibilityContributor());

            // 模拟 Role 切换（ApplyRole 清空 ExtraAllowedToolNames，但不影响独立贡献者）
            agent.Role!.ApplyRole(CodeAnalyzerRole.Definition);

            var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();
            Assert.Contains(visible, t => t.Name == "doc-write_WriteDoc");
        }
        finally { Cleanup(ws); }
    }
}
