using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// BasicTools 集成测试——验证反射注册、可见性、上下文构建端到端流程。
/// </summary>
public class BasicToolsIntegrationTests
{
    /// <summary>BasicTools 中 [ToolFunction] 方法的数量（含并入的 GetCurrentTime）。</summary>
    private const int ExpectedToolCount = 13;

    private static readonly string[] ExpectedToolNames =
    [
        "basis_OpenFileWindow", "basis_AdjustFileWindow", "basis_CloseFileWindow",
        "basis_WriteFile", "basis_ReplaceInFile",
        "basis_ListDirectory", "basis_CreateDirectory", "basis_DeleteFile",
        "basis_SearchFiles", "basis_SearchContent",
        "basis_GetWorkspaceInfo", "basis_ExecuteShell",
        "basis_GetCurrentTime"
    ];

    [Fact]
    public void ReflectionScan_AllToolsRegistered()
    {
        var agent = TestAgentFactory.Create();
        var scanner = new ToolReflectionScanner(agent.ToolRegistry!.Register);

        scanner.ScanType(typeof(BasicTools));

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
        scanner.ScanType(typeof(BasicTools));

        var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();

        // 白名单叠加模型：GeneralBusinessRole 白名单含 BasicTools 11 个（除 DeleteFile）
        Assert.Equal(ExpectedToolCount - 1, visible.Count);
        Assert.DoesNotContain(visible, t => t.Name == "basis_DeleteFile");
    }

    [Fact]
    public void Visibility_FileWindowModuleLoaded_白名单基线叠加()
    {
        var agent = TestAgentFactory.Create();
        var scanner = new ToolReflectionScanner(agent.ToolRegistry!.Register);
        scanner.ScanType(typeof(BasicTools));

        // 注册一个已加载的 FileWindowModule 作为可见性贡献者
        var module = new FileWindowModule("wid123", "/test/file.cs", "/test", 1, 120, 200, "UTF-8");
        module.LoadWindow("content");
        agent.ToolRegistry!.RegisterVisibilityContributor(module);

        var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();
        var visibleNames = visible.Select(t => t.Name).ToHashSet();

        // 白名单叠加模型：FileWindowModule 贡献 {Adjust,Close}（已在 Role 白名单基线），叠加不新增
        Assert.Equal(ExpectedToolCount - 1, visible.Count);
        Assert.Contains("basis_AdjustFileWindow", visibleNames);
        Assert.Contains("basis_CloseFileWindow", visibleNames);
    }

    [Fact]
    public void Visibility_FileWindowModuleNotLoaded_空集弃权基线可见()
    {
        var agent = TestAgentFactory.Create();
        var scanner = new ToolReflectionScanner(agent.ToolRegistry!.Register);
        scanner.ScanType(typeof(BasicTools));

        // 注册一个未加载的 FileWindowModule（贡献空集=弃权）
        var module = new FileWindowModule("wid123", "/test/file.cs", "/test", 1, 120, 200, "UTF-8");
        agent.ToolRegistry!.RegisterVisibilityContributor(module);

        var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();

        // 空集贡献=弃权，Role 白名单基线仍可见（11 个）
        Assert.Equal(ExpectedToolCount - 1, visible.Count);
    }

    [Fact]
    public void ContextBuild_OpenFileWindow_DocumentSectionContainsWindowContent()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ams-int-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(tempDir);
            File.WriteAllLines(Path.Combine(tempDir, "test_txt"), new[] { "line1", "line2", "line3" });

            // 打开文件窗口
            var context = new ToolCallContext("call-1", new Dictionary<string, object?>(), agent);
            BasicTools.OpenFileWindow("test_txt", context: context);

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
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ContextBuild_CloseFileWindow_DocumentSectionEmpty()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ams-int-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(tempDir);
            File.WriteAllLines(Path.Combine(tempDir, "test_txt"), new[] { "line1", "line2", "line3" });

            var context = new ToolCallContext("call-1", new Dictionary<string, object?>(), agent);
            BasicTools.OpenFileWindow("test_txt", context: context);
            var module = agent.GetModules<FileWindowModule>()[0];

            // 关闭窗口
            BasicTools.CloseFileWindow(module.WindowId, "任务方向改变", context);

            // 构建上下文
            var buildSystem = new Systems.ContextBuildSystem(agent.ContextManager!, agent);
            var request = buildSystem.Execute();

            // 不应有 file-window 消息（模块已完全删除）
            Assert.DoesNotContain(request.Messages, m => m.Tags.Contains("file-window"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ContextBuild_AdjustFileWindow_ContentUpdated()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ams-int-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var agent = TestAgentFactory.CreateWithWorkspaceRoot(tempDir);
            File.WriteAllLines(Path.Combine(tempDir, "multi.txt"),
                Enumerable.Range(1, 50).Select(i => $"line{i}"));

            var context = new ToolCallContext("call-1", new Dictionary<string, object?>(), agent);
            BasicTools.OpenFileWindow("multi.txt", context: context);
            var module = agent.GetModules<FileWindowModule>()[0];

            // 调整窗口到第 30 行
            BasicTools.AdjustFileWindow(module.WindowId, 30, context: context);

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
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
