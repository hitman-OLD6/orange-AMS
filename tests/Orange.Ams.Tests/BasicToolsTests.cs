using System.Text.Json;

using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// BasicTools 移植 + 框架扩展单元测试。
/// </summary>
[Collection("ams-tests")]
public class BasicToolsTests
{
    private readonly TestTempDirFixture _fixture;

    public BasicToolsTests(TestTempDirFixture fixture)
    {
        _fixture = fixture;
    }

    // ═══════════════════════════════════════════
    //  框架扩展测试
    // ═══════════════════════════════════════════

    [Fact]
    public void ToolFunctionFromMethod_ToolCallContext参数不进入Schema()
    {
        var method = typeof(SampleTools).GetMethod(nameof(SampleTools.GetWorkspaceRoot))!;
        var func = new ToolFunctionFromMethod(method);

        Assert.DoesNotContain(func.Parameters, p => p.Name == "context");
        Assert.Empty(func.Parameters); // 无业务参数
    }

    [Fact]
    public async Task ToolFunctionFromMethod_注入ToolCallContext_可访问Agent()
    {
        var method = typeof(SampleTools).GetMethod(nameof(SampleTools.GetWorkspaceRoot))!;
        var func = new ToolFunctionFromMethod(method);

        var tempDir = Path.GetTempPath();
        var agent = TestAgentFactory.CreateWithWorkspaceRoot(tempDir);
        var context = new ToolCallContext("call-1", new Dictionary<string, object?>(), agent);

        var result = await func.InvokeAsync(context, CancellationToken.None);

        Assert.Equal(ToolResultStatus.Success, result.Status);
        // 验证 context 被注入且可访问 Agent.Config!.WorkspaceRoot
        Assert.Contains("workspaceRoot", result.ResultJson);
    }

    [Fact]
    public async Task ToolFunctionFromMethod_识别ToolResult返回值_保留IsError()
    {
        var method = typeof(SampleTools).GetMethod(nameof(SampleTools.ReturnError))!;
        var func = new ToolFunctionFromMethod(method);

        var args = new Dictionary<string, object?> { ["message"] = "测试错误" };
        var context = new ToolCallContext("call-err", args, TestAgentFactory.Create());

        var result = await func.InvokeAsync(context, CancellationToken.None);

        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Equal("测试错误", result.ErrorMessage);
    }

    [Fact]
    public void ModuleBase_Register_agent为null_抛异常()
    {
        var module = new TestContextContributorModule("test");
        Assert.Throws<ArgumentNullException>(() => module.Register(null!));
    }

    [Fact]
    public void ModuleBase_Register_已注册_抛异常()
    {
        var agent = TestAgentFactory.Create();
        var module = new TestContextContributorModule("test");
        module.Register(agent);

        Assert.Throws<InvalidOperationException>(() => module.Register(agent));
    }

    [Fact]
    public void ModuleBase_Register_核心模块子类_抛异常()
    {
        var agent = TestAgentFactory.Create();
        var module = new ConfigModule();
        Assert.Throws<InvalidOperationException>(() => module.Register(agent));
    }

    [Fact]
    public void ModuleBase_Register_框架模块子类_抛异常()
    {
        var agent = TestAgentFactory.Create();
        var module = new ToolRegistryModule();
        Assert.Throws<InvalidOperationException>(() => module.Register(agent));
    }

    [Fact]
    public void ModuleBase_Register_普通模块_注册成功并可查询()
    {
        var agent = TestAgentFactory.Create();
        var module = new TestContextContributorModule("test");
        module.Register(agent);

        var found = agent.GetModule<TestContextContributorModule>();
        Assert.NotNull(found);
        Assert.Same(module, found);
    }

    [Fact]
    public void Agent_RemoveModule_注销后不可查询()
    {
        var agent = TestAgentFactory.Create();
        var module = new TestContextContributorModule("test");
        module.Register(agent);

        agent.RemoveModule(module);

        Assert.Null(agent.GetModule<TestContextContributorModule>());
    }

    [Fact]
    public void ContextManagerModule_UnregisterContributor_注销后不含()
    {
        var agent = TestAgentFactory.Create();
        var module = new TestContextContributorModule("test");
        module.Register(agent);
        agent.ContextManager!.RegisterContributor(module);

        agent.ContextManager!.UnregisterContributor(module);

        Assert.DoesNotContain(agent.ContextManager!.GetContributors(), c => c == module);
    }

    [Fact]
    public void ToolRegistryModule_UnregisterVisibilityContributor_注销后不含()
    {
        var agent = TestAgentFactory.Create();
        var contributor = new MockToolVisibilityContributor(["Tool1"]);
        agent.ToolRegistry!.RegisterVisibilityContributor(contributor);

        agent.ToolRegistry!.UnregisterVisibilityContributor(contributor);

        Assert.DoesNotContain(agent.ToolRegistry!.GetVisibilityContributors(), c => c == contributor);
    }

    // ═══════════════════════════════════════════
    //  FileWindowModule 测试
    // ═══════════════════════════════════════════

    [Fact]
    public void FileWindowModule_静态化_不再贡献工具可见性()
    {
        // ADR 0041：窗口模块不再实现 IToolVisibilityContributor（file-read 包由 Role 白名单静态提供）
        var module = new FileWindowModule("wid123", "/test/file.cs", "/test", 1, 120, 200, "UTF-8");
        module.LoadWindow("content");

        Assert.IsNotType<Orange.Ams.Tools.IToolVisibilityContributor>(module, exactMatch: false);
    }

    [Fact]
    public void FileWindowModule_Build_未加载_不注入条目()
    {
        var module = new FileWindowModule("wid123", "/test/file.cs", "/test", 1, 120, 200, "UTF-8");
        var operations = new ContextOperationContainer();
        var buildContext = new BuildContext();

        var result = module.Build(operations, buildContext);

        Assert.Empty(result.Operations);
    }

    [Fact]
    public void FileWindowModule_Build_已加载_注入一条Document消息()
    {
        var module = new FileWindowModule("wid123", "/test/file.cs", "/test", 1, 120, 200, "UTF-8");
        module.LoadWindow("窗口内容");
        var operations = new ContextOperationContainer();
        var buildContext = new BuildContext();

        var result = module.Build(operations, buildContext);

        var singleOp = Assert.Single(result.Operations);
        var inject = Assert.IsType<InjectOperation>(singleOp);
        Assert.Equal("document", inject.Section);
        var entry = Assert.IsType<SingleMessageEntry>(inject.Entry);
        Assert.Equal(AuthorRole.User, entry.Message.Author);
        Assert.Contains("file-window", entry.Message.Tags);
        Assert.Contains("窗口内容", entry.Message.Fragments[0].Content);
    }

    [Fact]
    public void FileWindowModule_AdjustWindow_更新元数据()
    {
        var module = new FileWindowModule("wid123", "/test/file.cs", "/test", 1, 120, 200, "UTF-8");
        module.LoadWindow("old content");

        module.AdjustWindow("new content", 50, 60, 200);

        // 新行为：FormattedContent 由模块内部生成，含 header + status 标注
        Assert.Contains("new content", module.FormattedContent);
        Assert.Equal(50, module.StartLine);
        Assert.Equal(60, module.LineCount);
        Assert.Equal(200, module.TotalLines);
    }

    // ═══════════════════════════════════════════
    //  BasicTools 工具测试
    // ═══════════════════════════════════════════

    /// <summary>创建虚拟根下临时目录作为 WorkspaceRoot，返回 (agent, tempDir)。</summary>
    private (Agent agent, string tempDir) CreateAgentWithTempWorkspace()
    {
        var tempDir = _fixture.CreateTempDir("ams-test");
        var agent = TestAgentFactory.CreateWithWorkspaceRoot(tempDir);
        return (agent, tempDir);
    }

    private static ToolCallContext CreateContext(Agent agent, string callId = "test-call")
        => new(callId, new Dictionary<string, object?>(), agent);

    // ── OpenFileWindow ──

    [Fact]
    public void OpenFileWindow_打开文本文件_返回windowId并注册模块()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        var filePath = Path.Combine(tempDir, "test_txt");
        File.WriteAllText(filePath, "line1\nline2\nline3\n");

        var result = FileReadTools.OpenFileWindow("test_txt", context: CreateContext(agent));

        var json = AssertNotError(result);
        Assert.Contains("windowId", json);
        Assert.Single(agent.GetModules<FileWindowModule>());
    }

    [Fact]
    public void OpenFileWindow_文件不存在_返回Error()
    {
        var (agent, _) = CreateAgentWithTempWorkspace();

        var result = FileReadTools.OpenFileWindow("nonexistent.txt", context: CreateContext(agent));

        AssertError(result, "文件不存在");
    }

    [Fact]
    public void OpenFileWindow_空文件_返回Error()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        File.WriteAllText(Path.Combine(tempDir, "empty.txt"), "");

        var result = FileReadTools.OpenFileWindow("empty.txt", context: CreateContext(agent));

        AssertError(result, "文件为空");
    }

    // ── AdjustFileWindow ──

    [Fact]
    public void AdjustFileWindow_调整窗口_元数据更新()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        var filePath = Path.Combine(tempDir, "multi.txt");
        File.WriteAllLines(filePath, Enumerable.Range(1, 100).Select(i => $"line{i}"));

        FileReadTools.OpenFileWindow("multi.txt", context: CreateContext(agent));
        var module = agent.GetModules<FileWindowModule>()[0];
        var windowId = module.WindowId;

        var result = FileReadTools.AdjustFileWindow(windowId, 50, context: CreateContext(agent));

        AssertNotError(result);
        Assert.Equal(50, module.StartLine);
    }

    [Fact]
    public void AdjustFileWindow_windowId不存在_返回Error()
    {
        var (agent, _) = CreateAgentWithTempWorkspace();

        var result = FileReadTools.AdjustFileWindow("nonexistent", 1, context: CreateContext(agent));

        AssertError(result, "文件窗口不存在");
    }

    [Fact]
    public void AdjustFileWindow_移动不连续位置_返回Error()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        var filePath = Path.Combine(tempDir, "multi.txt");
        File.WriteAllLines(filePath, Enumerable.Range(1, 600).Select(i => $"line{i}"));

        FileReadTools.OpenFileWindow("multi.txt", lineCount: 300, context: CreateContext(agent));
        var module = agent.GetModules<FileWindowModule>()[0];
        var windowId = module.WindowId;
        Assert.Equal(1, module.StartLine);

        // 移动：目标范围 [300,600] 与当前范围 [1,300] 无包含关系 → 拒绝（应新开窗口）
        var result = FileReadTools.AdjustFileWindow(windowId, 300, context: CreateContext(agent));

        AssertError(result, "无包含关系");
        Assert.Equal(1, module.StartLine); // 窗口未被修改
    }

    [Fact]
    public void AdjustFileWindow_扩大为超集_成功()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        var filePath = Path.Combine(tempDir, "multi.txt");
        File.WriteAllLines(filePath, Enumerable.Range(1, 600).Select(i => $"line{i}"));

        FileReadTools.OpenFileWindow("multi.txt", startLine: 100, lineCount: 100, context: CreateContext(agent));
        var module = agent.GetModules<FileWindowModule>()[0];
        var windowId = module.WindowId;
        Assert.Equal(100, module.StartLine);

        // 扩大：新范围 [1,300] 包含旧范围 [100,199]
        var result = FileReadTools.AdjustFileWindow(windowId, 1, lineCount: 300, context: CreateContext(agent));

        AssertNotError(result);
        Assert.Equal(1, module.StartLine);
        Assert.Equal(300, module.LineCount);
    }

    [Fact]
    public void AdjustFileWindow_缩小为子集_成功()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        var filePath = Path.Combine(tempDir, "multi.txt");
        File.WriteAllLines(filePath, Enumerable.Range(1, 600).Select(i => $"line{i}"));

        FileReadTools.OpenFileWindow("multi.txt", lineCount: 300, context: CreateContext(agent));
        var module = agent.GetModules<FileWindowModule>()[0];
        var windowId = module.WindowId;
        Assert.Equal(1, module.StartLine);

        // 缩小：新范围 [100,199] 为旧范围 [1,300] 的子集
        var result = FileReadTools.AdjustFileWindow(windowId, 100, lineCount: 100, context: CreateContext(agent));

        AssertNotError(result);
        Assert.Equal(100, module.StartLine);
        Assert.Equal(100, module.LineCount);
    }

    // ── CloseFileWindow ──

    [Fact]
    public void CloseFileWindow_关闭窗口_模块注销且返回值含元数据()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        var filePath = Path.Combine(tempDir, "test_txt");
        File.WriteAllText(filePath, "content\n");

        FileReadTools.OpenFileWindow("test_txt", context: CreateContext(agent));
        var module = agent.GetModules<FileWindowModule>()[0];

        var result = FileReadTools.CloseFileWindow(module.WindowId, "任务完成", CreateContext(agent));
        var json = AssertNotError(result);

        // 模块完全删除
        Assert.Empty(agent.GetModules<FileWindowModule>());
        Assert.DoesNotContain(agent.ContextManager!.GetContributors(), c => c == module);
        // 返回值含元数据
        Assert.Contains("window", json);
        Assert.Contains("relativePath", json);
        Assert.Contains("任务完成", json);
    }

    [Fact]
    public void CloseFileWindow_windowId不存在_返回Error()
    {
        var (agent, _) = CreateAgentWithTempWorkspace();

        var result = FileReadTools.CloseFileWindow("nonexistent", "测试", CreateContext(agent));

        AssertError(result, "文件窗口不存在");
    }

    // ── WriteFile ──

    [Fact]
    public void WriteFile_写入新文件_内容正确()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();

        var result = FileOpTools.WriteFile("new.txt", "hello world", CreateContext(agent));

        var json = AssertNotError(result);
        Assert.Contains("written", json);
        Assert.Equal("hello world", File.ReadAllText(Path.Combine(tempDir, "new.txt")));
    }

    [Fact]
    public void WriteFile_路径越界_返回Error()
    {
        var (agent, _) = CreateAgentWithTempWorkspace();

        var result = FileOpTools.WriteFile("../escape.txt", "content", CreateContext(agent));

        AssertError(result, "安全限制");
    }

    // ── ReplaceInFile ──

    [Fact]
    public void ReplaceInFile_唯一匹配_替换成功()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        File.WriteAllText(Path.Combine(tempDir, "replace.txt"), "foo bar baz");

        var result = FileOpTools.ReplaceInFile("replace.txt", "bar", "QUX", CreateContext(agent));

        var json = AssertNotError(result);
        Assert.Contains("replaced", json);
        Assert.Equal("foo QUX baz", File.ReadAllText(Path.Combine(tempDir, "replace.txt")));
    }

    [Fact]
    public void ReplaceInFile_零匹配_返回Error()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        File.WriteAllText(Path.Combine(tempDir, "replace.txt"), "foo bar baz");

        var result = FileOpTools.ReplaceInFile("replace.txt", "xyz", "QUX", CreateContext(agent));

        AssertError(result, "未找到匹配");
    }

    [Fact]
    public void ReplaceInFile_多处匹配_返回Error()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        File.WriteAllText(Path.Combine(tempDir, "replace.txt"), "foo foo foo");

        var result = FileOpTools.ReplaceInFile("replace.txt", "foo", "bar", CreateContext(agent));

        AssertError(result, "不唯一");
    }

    [Fact]
    public void ReplaceInFile_oldText含行号标记_返回Error()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        File.WriteAllText(Path.Combine(tempDir, "replace.txt"), "L1| content\nL2| more");

        var result = FileOpTools.ReplaceInFile("replace.txt", "L1| content", "replaced", CreateContext(agent));

        AssertError(result, "行号标记");
    }

    // ── ListDirectory ──

    [Fact]
    public void ListDirectory_列举条目_返回结果()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        File.WriteAllText(Path.Combine(tempDir, "a.txt"), "");
        Directory.CreateDirectory(Path.Combine(tempDir, "subdir"));

        var result = FileOpTools.ListDirectory(".", context: CreateContext(agent));

        var json = AssertNotError(result);
        Assert.Contains("a.txt", json);
        Assert.Contains("subdir", json);
    }

    [Fact]
    public void ListDirectory_目录不存在_返回Error()
    {
        var (agent, _) = CreateAgentWithTempWorkspace();

        var result = FileOpTools.ListDirectory("nonexistent", context: CreateContext(agent));

        AssertError(result, "目录不存在");
    }

    // ── CreateDirectory ──

    [Fact]
    public void CreateDirectory_创建嵌套目录_目录存在()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();

        var result = FileOpTools.CreateDirectory("a/b/c", CreateContext(agent));

        AssertNotError(result);
        Assert.True(Directory.Exists(Path.Combine(tempDir, "a/b/c")));
    }

    [Fact]
    public void CreateDirectory_路径越界_返回Error()
    {
        var (agent, _) = CreateAgentWithTempWorkspace();

        var result = FileOpTools.CreateDirectory("../escape", CreateContext(agent));

        AssertError(result, "安全限制");
    }

    // ── DeleteFile ──

    [Fact]
    public void DeleteFile_删除文件_文件不存在()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        var filePath = Path.Combine(tempDir, "delete.txt");
        File.WriteAllText(filePath, "content");

        var result = FileOpTools.DeleteFile("delete.txt", CreateContext(agent));

        AssertNotError(result);
        Assert.False(File.Exists(filePath));
    }

    [Fact]
    public void DeleteFile_文件不存在_返回Error()
    {
        var (agent, _) = CreateAgentWithTempWorkspace();

        var result = FileOpTools.DeleteFile("nonexistent.txt", CreateContext(agent));

        AssertError(result, "文件不存在");
    }

    [Fact]
    public void DeleteFile_路径越界_返回Error()
    {
        var (agent, _) = CreateAgentWithTempWorkspace();

        var result = FileOpTools.DeleteFile("../escape.txt", CreateContext(agent));

        AssertError(result, "安全限制");
    }

    // ── SearchFiles ──

    [Fact]
    public void SearchFiles_按模式搜索_返回匹配()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        File.WriteAllText(Path.Combine(tempDir, "a.cs"), "");
        File.WriteAllText(Path.Combine(tempDir, "b.txt"), "");

        var result = FileFindTools.SearchFiles("*.cs", context: CreateContext(agent));

        var json = AssertNotError(result);
        Assert.Contains("a.cs", json);
        Assert.DoesNotContain("b.txt", json);
    }

    [Fact]
    public void SearchFiles_目录不存在_返回Error()
    {
        var (agent, _) = CreateAgentWithTempWorkspace();

        var result = FileFindTools.SearchFiles("*.cs", "nonexistent", context: CreateContext(agent));

        AssertError(result, "目录不存在");
    }

    // ── SearchContent ──

    [Fact]
    public void SearchContent_搜索命中_返回上下文()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        File.WriteAllLines(Path.Combine(tempDir, "search.txt"),
            new[] { "line1", "target", "line3", "line4", "line5" });

        var result = FileFindTools.SearchContent("target", context: CreateContext(agent));

        var json = AssertNotError(result);
        Assert.Contains("target", json);
        Assert.Contains("search.txt", json);
    }

    [Fact]
    public void SearchContent_目录不存在_返回Error()
    {
        var (agent, _) = CreateAgentWithTempWorkspace();

        var result = FileFindTools.SearchContent("query", "nonexistent", context: CreateContext(agent));

        AssertError(result, "目录不存在");
    }

    // ── GetWorkspaceInfo ──

    [Fact]
    public void GetWorkspaceInfo_无窗口_openWindows为空()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();

        var result = WorkspaceTools.GetWorkspaceInfo(CreateContext(agent));

        var json = SerializeResult(result);
        Assert.Contains(tempDir.Replace("\\", "/"), json);
        Assert.Contains("\"openWindows\":[]", json);
    }

    [Fact]
    public void GetWorkspaceInfo_有窗口_openWindows含窗口信息()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        File.WriteAllText(Path.Combine(tempDir, "test_txt"), "content\n");
        FileReadTools.OpenFileWindow("test_txt", context: CreateContext(agent));

        var result = WorkspaceTools.GetWorkspaceInfo(CreateContext(agent));

        var json = SerializeResult(result);
        Assert.Contains("openWindows", json);
        Assert.Contains("windowId", json);
    }

    // ── ExecuteShell ──

    [Fact]
    public async Task ExecuteShell_echo命令_stdout正确()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();

        var result = await ShellTools.ExecuteShell(
            OperatingSystem.IsWindows() ? "echo hello" : "echo hello",
            context: CreateContext(agent));

        var json = SerializeResult(result);
        Assert.Contains("hello", json);
    }

    [Fact]
    public async Task ExecuteShell_超时_timedOut为true()
    {
        var (agent, _) = CreateAgentWithTempWorkspace();

        var result = await ShellTools.ExecuteShell(
            OperatingSystem.IsWindows() ? "ping -n 100 127.0.0.1" : "sleep 100",
            timeoutSeconds: 1,
            context: CreateContext(agent));

        var json = SerializeResult(result);
        Assert.Contains("\"timedOut\":true", json);
    }

    // ═══════════════════════════════════════════
    //  .ams/skills 只读放开（Skill 多文件访问）
    // ═══════════════════════════════════════════

    [Fact]
    public void OpenFileWindow_amsSkills子目录_仍拦截()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        var skillFile = Path.Combine(tempDir, ".ams", "skills", "gw", "reference.md");
        Directory.CreateDirectory(Path.GetDirectoryName(skillFile)!);
        File.WriteAllText(skillFile, "辅助文档内容\n");

        // skill 内容禁止经通用文件窗口读取（一律走 ReadSkill 受控注入）
        var result = FileReadTools.OpenFileWindow(".ams/skills/gw/reference.md", context: CreateContext(agent));
        AssertError(result, "文件不存在");
    }

    [Fact]
    public void OpenFileWindow_amsArchives_仍拦截()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        var file = Path.Combine(tempDir, ".ams", "archives", "secret.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "敏感内容\n");

        var result = FileReadTools.OpenFileWindow(".ams/archives/secret.txt", context: CreateContext(agent));
        AssertError(result, "文件不存在");
    }

    [Fact]
    public void ListDirectory_amsSkills_可见文件()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        var skillDir = Path.Combine(tempDir, ".ams", "skills", "gw");
        Directory.CreateDirectory(skillDir);
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), "---\nname: G\ndescription: d\n---\n\n正文");
        Directory.CreateDirectory(Path.Combine(skillDir, "scripts"));
        File.WriteAllText(Path.Combine(skillDir, "scripts", "verify.sh"), "echo ok");

        var result = FileOpTools.ListDirectory(".ams/skills/gw", context: CreateContext(agent));
        var json = AssertNotError(result);
        Assert.Contains("SKILL.md", json);
        Assert.Contains("scripts", json);
    }

    [Fact]
    public void ListDirectory_根目录_ams隐藏()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        Directory.CreateDirectory(Path.Combine(tempDir, ".ams", "skills"));
        File.WriteAllText(Path.Combine(tempDir, "normal.txt"), "内容");

        var result = FileOpTools.ListDirectory(".", context: CreateContext(agent));
        var json = AssertNotError(result);
        // .ams 从根目录概览隐藏；普通文件可见
        Assert.DoesNotContain(".ams", json);
        Assert.Contains("normal.txt", json);
    }

    [Fact]
    public void SearchContent_amsSkills_可搜索()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        var skillDir = Path.Combine(tempDir, ".ams", "skills", "gw");
        Directory.CreateDirectory(skillDir);
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), "---\nname: G\ndescription: d\n---\n\n专有标记词TARGET");

        var result = FileFindTools.SearchContent("TARGET", context: CreateContext(agent));
        var json = AssertNotError(result);
        Assert.Contains("SKILL.md", json);
    }

    [Fact]
    public void WriteFile_amsSkills_仍拦截()
    {
        var (agent, tempDir) = CreateAgentWithTempWorkspace();
        Directory.CreateDirectory(Path.Combine(tempDir, ".ams", "skills"));

        var result = FileOpTools.WriteFile(".ams/skills/evil.md", "内容", CreateContext(agent));
        AssertError(result, "受保护目录");
    }

    // ═══════════════════════════════════════════
    //  辅助断言方法
    // ═══════════════════════════════════════════

    private static string SerializeResult(object result)
    {
        if (result is ToolResult tr)
            return tr.ResultJson;
        var options = new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        return JsonSerializer.Serialize(result, result.GetType(), options);
    }

    private static string AssertNotError(object result)
    {
        var json = SerializeResult(result);
        Assert.DoesNotContain("\"error\"", json);
        return json;
    }

    private static void AssertError(object result, string expectedSubstring)
    {
        var tr = Assert.IsType<ToolResult>(result);
        Assert.Equal(ToolResultStatus.Error, tr.Status);
        Assert.Contains(expectedSubstring, tr.ErrorMessage);
    }
}
