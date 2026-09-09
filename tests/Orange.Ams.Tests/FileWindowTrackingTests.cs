using Orange.Ams.Context;
using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 文件窗口自动追踪集成测试——模拟"打开窗口→修改文件→Build 自动刷新"的真实场景。
/// </summary>
[Collection("ams-tests")]
public class FileWindowTrackingTests : IDisposable
{
    private readonly string _tempDir;

    public FileWindowTrackingTests(TestTempDirFixture fixture)
    {
        _tempDir = fixture.CreateTempDir("ams-fwt");
    }

    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    // ═══════════════════════════════════════════
    //  核心场景：打开窗口 → 改一行 → Build 不 stale
    // ═══════════════════════════════════════════

    [Fact]
    public void 开窗口后修改一行_Build不标Stale()
    {
        // 1. 创建初始文件
        var filePath = Path.Combine(_tempDir, "code.cs");
        var lines = Enumerable.Range(1, 50).Select(i => $"    public void Method{i}() {{ Console.WriteLine({i}); }}").ToList();
        File.WriteAllLines(filePath, lines);

        // 2. 打开窗口（行 1-50）
        var agent = TestAgentFactory.CreateWithWorkspaceRoot(_tempDir);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);
        FileReadTools.OpenFileWindow("code.cs", lineCount: 50, context: context);
        var module = agent.GetModules<FileWindowModule>()[0];

        Assert.False(module.IsStale);
        Assert.True(module.IsLoaded);

        // 3. 修改文件：只改第 25 行
        lines[24] = "    public void Method25() {{ Console.WriteLine(999); }}"; // was ${25}
        File.WriteAllLines(filePath, lines);

        // 4. 模拟 Build → 自动追踪刷新
        var operations = new ContextOperationContainer();
        module.Build(operations, new BuildContext());

        // 5. 关键断言：不标 Stale
        Assert.False(module.IsStale, $"窗口不应标Stale，原因: {module.StaleReason}");
        // 行号可能不变（精确匹配失败但模糊匹配成功，内容在新位置且接近原位置）
    }

    [Fact]
    public void 开窗口后改一行_Build后内容含新行()
    {
        var filePath = Path.Combine(_tempDir, "code.cs");
        var lines = Enumerable.Range(1, 30).Select(i => $"line{i}: original content here").ToList();
        File.WriteAllLines(filePath, lines);

        var agent = TestAgentFactory.CreateWithWorkspaceRoot(_tempDir);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);
        FileReadTools.OpenFileWindow("code.cs", lineCount: 30, context: context);
        var module = agent.GetModules<FileWindowModule>()[0];

        // 修改第 10 行
        lines[9] = "line10: MODIFIED content here!";
        File.WriteAllLines(filePath, lines);

        // Build
        module.Build(new ContextOperationContainer(), new BuildContext());

        Assert.False(module.IsStale, $"窗口标Stale: {module.StaleReason}");
        Assert.Contains("MODIFIED", module.FormattedContent);
    }

    [Fact]
    public void 开窗口后大改_Build标Stale()
    {
        var filePath = Path.Combine(_tempDir, "code.cs");
        var originalLines = Enumerable.Range(1, 20).Select(i => $"original line {i}: fixed content").ToList();
        File.WriteAllLines(filePath, originalLines);

        var agent = TestAgentFactory.CreateWithWorkspaceRoot(_tempDir);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);
        FileReadTools.OpenFileWindow("code.cs", lineCount: 20, context: context);
        var module = agent.GetModules<FileWindowModule>()[0];

        // 彻底改写
        var newLines = Enumerable.Range(1, 20).Select(i => $"completely different content {i * 100}").ToList();
        File.WriteAllLines(filePath, newLines);

        module.Build(new ContextOperationContainer(), new BuildContext());

        Assert.True(module.IsStale, "内容彻底改变应标Stale");
    }

    [Fact]
    public void 短行内容_每行一个数字_改一行不标Stale()
    {
        // 复现用户场景：文件每行一个数字，全部 < k=5，k-mer 匹配完全失效
        var filePath = Path.Combine(_tempDir, "numbers.txt");
        var lines = Enumerable.Range(1, 100).Select(i => i.ToString()).ToList();
        File.WriteAllLines(filePath, lines);

        var agent = TestAgentFactory.CreateWithWorkspaceRoot(_tempDir);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);
        FileReadTools.OpenFileWindow("numbers.txt", lineCount: 50, context: context);
        var module = agent.GetModules<FileWindowModule>()[0];

        // 改一行：42 → 999
        lines[41] = "999";
        File.WriteAllLines(filePath, lines);

        module.Build(new ContextOperationContainer(), new BuildContext());

        Assert.False(module.IsStale, $"短行内容改一行不应标Stale: {module.StaleReason}");
        Assert.Contains("999", module.FormattedContent);
    }

    [Fact]
    public void 短行内容_改多行过半_标Stale()
    {
        var filePath = Path.Combine(_tempDir, "numbers2.txt");
        var lines = Enumerable.Range(1, 50).Select(i => i.ToString()).ToList();
        File.WriteAllLines(filePath, lines);

        var agent = TestAgentFactory.CreateWithWorkspaceRoot(_tempDir);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);
        FileReadTools.OpenFileWindow("numbers2.txt", lineCount: 30, context: context);
        var module = agent.GetModules<FileWindowModule>()[0];

        // 改 20 行（超过一半）
        for (var i = 0; i < 20; i++)
            lines[i] = (i * 1000).ToString();
        File.WriteAllLines(filePath, lines);

        module.Build(new ContextOperationContainer(), new BuildContext());

        Assert.True(module.IsStale, "超半数行被改写应标Stale");
    }

    [Fact]
    public void 开窗口后稍微调整_Build不标Stale且行号更新()
    {
        var filePath = Path.Combine(_tempDir, "code.cs");
        // 在第 1 行前插入一些内容
        File.WriteAllLines(filePath, new[]
        {
            "// Header comment",
            "#define FLAG",
            "",
            "using System;",
            "class MyClass {",
            "    int x = 5;",
            "    void Foo() { }",
            "}"
        });

        var agent = TestAgentFactory.CreateWithWorkspaceRoot(_tempDir);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);
        // 打开窗口从第 4 行开始（"using System;"）
        FileReadTools.OpenFileWindow("code.cs", startLine: 4, lineCount: 5, context: context);
        var module = agent.GetModules<FileWindowModule>()[0];
        var originalStartLine = module.StartLine;

        // 在原内容前插入 2 行
        var newLines = new List<string>
        {
            "// New comment",   // +2 lines before original content
            "#pragma warning disable",
            "// Header comment",
            "#define FLAG",
            "",
            "using System;",
            "class MyClass {",
            "    int x = 10;",   // <-- 改了这一行
            "    void Foo() { }",
            "}"
        };
        File.WriteAllLines(filePath, newLines);

        module.Build(new ContextOperationContainer(), new BuildContext());

        Assert.False(module.IsStale, $"窗口标Stale: {module.StaleReason}");
        // 行号应该下移 2
        Assert.Equal(originalStartLine + 2, module.StartLine);
    }
}
