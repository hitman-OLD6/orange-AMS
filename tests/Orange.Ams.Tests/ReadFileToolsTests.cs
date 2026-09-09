using System.Text.Json;
using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 传统直接阅读工具（ReadFile，file-read 包）测试（ADR 0042）。
/// 覆盖：内容返回（无行号标记）、行范围、路径校验（不存在/工作区外/工作区文档/二进制）。
/// </summary>
[Collection("ams-tests")]
public class ReadFileToolsTests : IDisposable
{
    private readonly string _tempDir;

    public ReadFileToolsTests(TestTempDirFixture fixture)
    {
        _tempDir = fixture.CreateTempDir("ams-rft");
    }

    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    [Fact]
    public void ReadFile_返回内容_无行号标记()
    {
        File.WriteAllText(Path.Combine(_tempDir, "sample.cs"), "line1\nline2\nline3\n");
        var agent = TestAgentFactory.CreateWithWorkspaceRoot(_tempDir);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);

        var result = ReadFileTools.ReadFile("sample.cs", context: context);
        var node = JsonSerializer.SerializeToNode(result) as JsonObject;

        Assert.NotNull(node);
        Assert.Equal(3, node!["totalLines"]?.GetValue<int>());
        Assert.Equal(1, node["startLine"]?.GetValue<int>());
        Assert.Equal(3, node["endLine"]?.GetValue<int>());
        var content = node["content"]?.GetValue<string>();
        Assert.Equal("line1\nline2\nline3", content);
        Assert.DoesNotContain("L1|", content);
    }

    [Fact]
    public void ReadFile_行范围_返回指定区间()
    {
        File.WriteAllLines(Path.Combine(_tempDir, "range.cs"), Enumerable.Range(1, 50).Select(i => $"line{i}"));
        var agent = TestAgentFactory.CreateWithWorkspaceRoot(_tempDir);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);

        var result = ReadFileTools.ReadFile("range.cs", startLine: 10, lineCount: 5, context: context);
        var node = JsonSerializer.SerializeToNode(result) as JsonObject;

        Assert.NotNull(node);
        Assert.Equal(10, node!["startLine"]?.GetValue<int>());
        Assert.Equal(14, node["endLine"]?.GetValue<int>());
        Assert.Equal("line10\nline11\nline12\nline13\nline14", node["content"]?.GetValue<string>());
    }

    [Fact]
    public void ReadFile_起始行超界_钳制到末行()
    {
        File.WriteAllLines(Path.Combine(_tempDir, "short.cs"), new[] { "a", "b" });
        var agent = TestAgentFactory.CreateWithWorkspaceRoot(_tempDir);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);

        var result = ReadFileTools.ReadFile("short.cs", startLine: 999, lineCount: 120, context: context);
        var node = JsonSerializer.SerializeToNode(result) as JsonObject;

        Assert.NotNull(node);
        Assert.Equal(2, node!["startLine"]?.GetValue<int>());
        Assert.Equal(2, node["endLine"]?.GetValue<int>());
    }

    [Fact]
    public void ReadFile_文件不存在_报错()
    {
        var agent = TestAgentFactory.CreateWithWorkspaceRoot(_tempDir);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);

        var result = ReadFileTools.ReadFile("nope.cs", context: context);

        Assert.IsType<ToolResult>(result);
        Assert.Equal(ToolResultStatus.Error, ((ToolResult)result).Status);
    }

    [Fact]
    public void ReadFile_工作区外_报错()
    {
        var agent = TestAgentFactory.CreateWithWorkspaceRoot(_tempDir);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);
        var outside = Path.Combine(Path.GetTempPath(), "outside_" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(outside, "x");
        try
        {
            var result = ReadFileTools.ReadFile(outside, context: context);
            Assert.IsType<ToolResult>(result);
            Assert.Equal(ToolResultStatus.Error, ((ToolResult)result).Status);
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public void ReadFile_工作区文档_拒绝()
    {
        // 根目录 USER.md 属工作区文档（仅 workspace-doc 工具可访问），静默拒绝
        File.WriteAllText(Path.Combine(_tempDir, "USER.md"), "user doc");
        var agent = TestAgentFactory.CreateWithWorkspaceRoot(_tempDir);
        var context = new ToolCallContext("call", new Dictionary<string, object?>(), agent);

        var result = ReadFileTools.ReadFile("USER.md", context: context);

        Assert.IsType<ToolResult>(result);
        Assert.Equal(ToolResultStatus.Error, ((ToolResult)result).Status);
    }
}
