using Orange.Ams.AiService;
using Orange.Ams.Handles;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// BasicTools 集成测试——验证反射注册、可见性、上下文构建端到端流程。
/// </summary>
[Collection("ams-tests")]
public class BasicToolsIntegrationTests
{
    private readonly TestTempDirFixture _fixture;

    public BasicToolsIntegrationTests(TestTempDirFixture fixture)
    {
        _fixture = fixture;
    }

    /// <summary>BasicTools 中 [ToolFunction] 方法的数量（含并入的 GetCurrentTime）。</summary>
    private const int ExpectedToolCount = 13;

    private static readonly string[] ExpectedToolNames =
    [
        "file-window_OpenFileWindow", "file-window_AdjustFileWindow", "file-window_CloseFileWindow",
        "file-op_WriteFile", "file-op_ReplaceInFile",
        "file-op_ListDirectory", "file-op_CreateDirectory", "file-op_DeleteFile",
        "file-find_SearchFiles", "file-find_SearchContent",
        "workspace_GetWorkspaceInfo", "shell_ExecuteShell",
        "workspace_GetCurrentTime"
    ];

    [Fact]
    public void ReflectionScan_AllToolsRegistered()
    {
        var agent = TestAgentFactory.Create();
        var scanner = new ToolReflectionScanner(agent.ToolRegistry!.Register);

        foreach (var type in new[]
        {
            typeof(FileReadTools), typeof(FileFindTools), typeof(FileOpTools),
            typeof(WorkspaceTools), typeof(ShellTools)
        })
        {
            scanner.ScanType(type);
        }

        var tools = agent.ToolRegistry!.GetAll();
        Assert.Equal(ExpectedToolCount, tools.Count);

        foreach (var name in ExpectedToolNames)
        {
            Assert.Contains(tools, t => t.Name == name);
        }
    }

    [Fact]
    public void Visibility_仅Role白名单内工具可见()
    {
        var agent = TestAgentFactory.Create();
        var scanner = new ToolReflectionScanner(agent.ToolRegistry!.Register);
        foreach (var type in new[]
        {
            typeof(FileReadTools), typeof(FileFindTools), typeof(FileOpTools),
            typeof(WorkspaceTools), typeof(ShellTools)
        })
        {
            scanner.ScanType(type);
        }

        var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();

        // 白名单叠加模型：GeneralBusinessRole 白名单含 BasicTools 12 个（除 DeleteFile）
        // ADR 0042：enableFileWindow 默认 false → file-window 包 3 工具被排除，余 9 个可见
        Assert.Equal(ExpectedToolCount - 4, visible.Count);
        Assert.DoesNotContain(visible, t => t.Name == "file-op_DeleteFile");
    }

    [Fact]
    public void Visibility_FileWindowModuleLoaded_白名单基线叠加()
    {
        // ADR 0042：显式启用文件窗口（enableFileWindow=true）→ file-window 包可见
        var agent = CreateAgent(fileWindowEnabled: true);
        var scanner = new ToolReflectionScanner(agent.ToolRegistry!.Register);
        foreach (var type in new[]
        {
            typeof(FileReadTools), typeof(FileFindTools), typeof(FileOpTools),
            typeof(WorkspaceTools), typeof(ShellTools)
        })
        {
            scanner.ScanType(type);
        }

        // ADR 0041：窗口模块不再贡献工具可见性——file-window 包由 Role 白名单静态提供。
        // 注册窗口模块后工具表不变（窗口状态不改变 tools 数组）。
        var module = new FileWindowModule("wid123", "/test/file.cs", "/test", 1, 120, 200, "UTF-8");
        module.LoadWindow("content");
        module.Register(agent);

        var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();
        var visibleNames = visible.Select(t => t.Name).ToHashSet();

        // 静态提供：Adjust/Close 因 Role 白名单常驻，与窗口加载与否无关
        Assert.Contains("file-window_AdjustFileWindow", visibleNames);
        Assert.Contains("file-window_CloseFileWindow", visibleNames);
        // ADR 0042：bool=true 排除 file-read（直接阅读）
        Assert.DoesNotContain("file-read_ReadFile", visibleNames);
    }

    [Fact]
    public void Visibility_FileWindowModuleNotLoaded_空集弃权基线可见()
    {
        var agent = TestAgentFactory.Create();
        var scanner = new ToolReflectionScanner(agent.ToolRegistry!.Register);
        foreach (var type in new[]
        {
            typeof(FileReadTools), typeof(FileFindTools), typeof(FileOpTools),
            typeof(WorkspaceTools), typeof(ShellTools)
        })
        {
            scanner.ScanType(type);
        }

        // ADR 0041：未加载的窗口模块不再参与可见性（接口已移除）。工具表仅由 Role 白名单决定。
        var module = new FileWindowModule("wid123", "/test/file.cs", "/test", 1, 120, 200, "UTF-8");
        module.Register(agent);

        var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();

        // Role 白名单基线仍可见（9 个：12 - file-window 3；ADR 0042 bool 默认 false 排除窗口包）
        Assert.Equal(ExpectedToolCount - 4, visible.Count);
    }

    [Fact]
    public void ContextBuild_OpenFileWindow_DocumentSectionContainsWindowContent()
    {
        var tempDir = _fixture.CreateTempDir("ams-int");
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(tempDir);
            File.WriteAllLines(Path.Combine(tempDir, "test_txt"), new[] { "line1", "line2", "line3" });

            // 打开文件窗口
            var context = new ToolCallContext("call-1", new Dictionary<string, object?>(), agent);
            FileReadTools.OpenFileWindow("test_txt", context: context);

            // 构建上下文
            var buildSystem = new Systems.ContextBuildSystem(agent.ContextManager!, agent);
            var request = buildSystem.Execute();

            // document section 的窗口内容应在消息中
            var windowMessage = request.Messages
                .FirstOrDefault(m => m.Tags.Contains("file-window"));
            Assert.NotNull(windowMessage);
            Assert.Equal(AuthorRole.User, windowMessage!.Author);
            Assert.Contains("[FileWindow", windowMessage.Fragments[0].Content);
            Assert.Contains("test_txt", windowMessage.Fragments[0].Content);
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public void ContextBuild_CloseFileWindow_DocumentSectionEmpty()
    {
        var tempDir = _fixture.CreateTempDir("ams-int");
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(tempDir);
            File.WriteAllLines(Path.Combine(tempDir, "test_txt"), new[] { "line1", "line2", "line3" });

            var context = new ToolCallContext("call-1", new Dictionary<string, object?>(), agent);
            FileReadTools.OpenFileWindow("test_txt", context: context);
            var module = agent.GetModules<FileWindowModule>()[0];

            // 关闭窗口
            FileReadTools.CloseFileWindow(module.WindowId, "任务方向改变", context);

            // 构建上下文
            var buildSystem = new Systems.ContextBuildSystem(agent.ContextManager!, agent);
            var request = buildSystem.Execute();

            // 不应有 file-window 消息（模块已完全删除）
            Assert.DoesNotContain(request.Messages, m => m.Tags.Contains("file-window"));
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public void ContextBuild_AdjustFileWindow_ContentUpdated()
    {
        var tempDir = _fixture.CreateTempDir("ams-int");
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(tempDir);
            File.WriteAllLines(Path.Combine(tempDir, "multi.txt"),
                Enumerable.Range(1, 50).Select(i => $"line{i}"));

            var context = new ToolCallContext("call-1", new Dictionary<string, object?>(), agent);
            FileReadTools.OpenFileWindow("multi.txt", context: context);
            var module = agent.GetModules<FileWindowModule>()[0];

            // 调整窗口到第 30 行
            FileReadTools.AdjustFileWindow(module.WindowId, 30, context: context);

            // 构建上下文
            var buildSystem = new Systems.ContextBuildSystem(agent.ContextManager!, agent);
            var request = buildSystem.Execute();

            var windowMessage = request.Messages
                .FirstOrDefault(m => m.Tags.Contains("file-window"));
            Assert.NotNull(windowMessage);
            // 窗口内容应包含第 30 行
            Assert.Contains("L30|", windowMessage!.Fragments[0].Content);
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    /// <summary>创建指定文件窗口开关的 Agent（agent 级特例覆盖，ADR 0042）。</summary>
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
