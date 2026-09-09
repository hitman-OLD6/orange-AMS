using System.Text.Json;

using Orange.Ams.Definitions;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// linter 工具级测试：路径边界、输出结构、目录模式、15 角色白名单完整性。
/// </summary>
[Collection("ams-tests")]
public class LintToolsTests
{
    private readonly TestTempDirFixture _fixture;

    public LintToolsTests(TestTempDirFixture fixture)
    {
        _fixture = fixture;
    }

    private string CreateTempDir()
        => _fixture.CreateTempDir("ams-lint");

    private static ToolCallContext CreateContext(string workspaceRoot)
    {
        var agent = TestAgentFactory.CreateWithWorkspaceRoot(workspaceRoot);
        return new ToolCallContext("call-1", new Dictionary<string, object?>(), agent);
    }

    // ═══════════════════════════════════════════
    //  LintCode 路径边界
    // ═══════════════════════════════════════════

    [Fact]
    public async Task LintCode_工作区外路径_返回错误()
    {
        var workspace = CreateTempDir();
        var outside = Path.Combine(_fixture.Root, "ams-lint-outside-" + Guid.NewGuid().ToString("N")[..8] + ".cs");
        try
        {
            File.WriteAllText(outside, "class X { }");
            var ctx = CreateContext(workspace);
            var result = await LintTools.LintCode(new List<string> { outside }, null, ctx, CancellationToken.None);
            var tr = Assert.IsType<ToolResult>(result);
            Assert.Equal(ToolResultStatus.Error, tr.Status);
            Assert.Contains("工作区", tr.ErrorMessage);
        }
        finally
        {
            // 临时文件由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public async Task LintCode_非法语言参数_返回错误()
    {
        var workspace = CreateTempDir();
        try
        {
            var ctx = CreateContext(workspace);
            var result = await LintTools.LintCode(new List<string> { "a.cs" }, "nosuchlang", ctx, CancellationToken.None);
            var tr = Assert.IsType<ToolResult>(result);
            Assert.Equal(ToolResultStatus.Error, tr.Status);
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public async Task LintCode_空paths_返回错误()
    {
        var workspace = CreateTempDir();
        try
        {
            var ctx = CreateContext(workspace);
            var result = await LintTools.LintCode(new List<string>(), null, ctx, CancellationToken.None);
            var tr = Assert.IsType<ToolResult>(result);
            Assert.Equal(ToolResultStatus.Error, tr.Status);
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    // ═══════════════════════════════════════════
    //  LintCode 输出结构
    // ═══════════════════════════════════════════

    [Fact]
    public async Task LintCode_CSharp语法错误_输出结构化JSON()
    {
        var workspace = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(workspace, "bad.cs"), "class X { void M( { }");
            var ctx = CreateContext(workspace);
            var result = await LintTools.LintCode(new List<string> { "bad.cs" }, null, ctx, CancellationToken.None);

            var json = JsonSerializer.Serialize(result);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            Assert.True(root.TryGetProperty("summary", out var summary));
            Assert.True(summary.GetProperty("errorCount").GetInt32() >= 1);

            Assert.True(root.TryGetProperty("results", out var results));
            Assert.True(results.GetArrayLength() >= 1);
            var first = results[0];
            Assert.Equal("full", first.GetProperty("mode").GetString());
            Assert.Equal("csharp", first.GetProperty("language").GetString());
            Assert.True(first.TryGetProperty("diagnostics", out var diags));
            Assert.True(diags.GetArrayLength() >= 1);
            var d = diags[0];
            Assert.True(d.TryGetProperty("line", out _));
            Assert.True(d.TryGetProperty("column", out _));
            Assert.True(d.TryGetProperty("severity", out _));
            Assert.True(d.TryGetProperty("message", out _));
            Assert.True(d.TryGetProperty("rule", out _));
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public async Task LintCode_多CSharp文件_编译级诊断()
    {
        var workspace = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(workspace, "a.cs"), "class A { MissingType field; }");
            File.WriteAllText(Path.Combine(workspace, "b.cs"), "class B { }");
            var ctx = CreateContext(workspace);
            var result = await LintTools.LintCode(new List<string> { "a.cs", "b.cs" }, null, ctx, CancellationToken.None);

            var json = JsonSerializer.Serialize(result);
            using var doc = JsonDocument.Parse(json);
            var results = doc.RootElement.GetProperty("results");
            Assert.Equal(2, results.GetArrayLength());
            // CS0246 引用类错误归类标注（中文经 JsonDocument 解码后检查）
            var diags = results[0].GetProperty("diagnostics");
            var cs0246 = Assert.Single(diags.EnumerateArray(), d => d.GetProperty("code").GetString() == "CS0246");
            Assert.Contains("缺少项目引用", cs0246.GetProperty("message").GetString());
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public async Task LintCode_未知扩展名_标记跳过()
    {
        var workspace = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(workspace, "a.txt"), "hello");
            var ctx = CreateContext(workspace);
            var result = await LintTools.LintCode(new List<string> { "a.txt" }, null, ctx, CancellationToken.None);

            var json = JsonSerializer.Serialize(result);
            using var doc = JsonDocument.Parse(json);
            Assert.Equal(1, doc.RootElement.GetProperty("summary").GetProperty("skippedFiles").GetInt32());
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public async Task LintCode_多文件诊断_应用键名剥离()
    {
        // 6 文件 × 各 1 条语法错误 → diagnostics ≥5 剥离为 {keys, values}（对齐 SearchFile 风格）
        var workspace = CreateTempDir();
        try
        {
            var paths = new List<string>();
            for (var i = 0; i < 6; i++)
            {
                var file = Path.Combine(workspace, $"bad{i}.cs");
                File.WriteAllText(file, $"class Bad{i} {{ void M( {{ }}");
                paths.Add(Path.GetFileName(file));
            }
            var ctx = CreateContext(workspace);
            var result = await LintTools.LintCode(paths, null, ctx, CancellationToken.None);

            var json = JsonSerializer.Serialize(result);
            using var doc = JsonDocument.Parse(json);
            var results = doc.RootElement.GetProperty("results");
            // results 数组 6 条结构一致 → 剥离为 {keys, values}
            Assert.True(results[0].TryGetProperty("keys", out _));
            Assert.True(results[0].TryGetProperty("values", out _));
            // 每条剥离后的 result values 元素含诊断（diagnostics 在保留下来的对象字段中）
            var firstValue = results[0].GetProperty("values")[0];
            Assert.True(firstValue.GetArrayLength() >= 1);
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public async Task LintCode_结果过大_返回错误与统计()
    {
        // 40 文件 × 各 1 条语法错误 → 返回 JSON > 2000 字符 → ToolResult.Error + 统计（无正文）
        var workspace = CreateTempDir();
        try
        {
            var paths = new List<string>();
            for (var i = 0; i < 40; i++)
            {
                var file = Path.Combine(workspace, $"many{i}.cs");
                File.WriteAllText(file, $"class Many{i} {{ void M( {{ }}");
                paths.Add(Path.GetFileName(file));
            }
            var ctx = CreateContext(workspace);
            var result = await LintTools.LintCode(paths, null, ctx, CancellationToken.None);

            var tr = Assert.IsType<ToolResult>(result);
            Assert.Equal(ToolResultStatus.Error, tr.Status);
            Assert.Contains("检查结果过大", tr.ErrorMessage);
            Assert.Contains("涉及文件数", tr.ErrorMessage);
            Assert.Contains("按错误码分布", tr.ErrorMessage);
            Assert.Contains("CS", tr.ErrorMessage); // 含错误码计数
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    // ═══════════════════════════════════════════
    //  LintDirectory
    // ═══════════════════════════════════════════

    [Fact]
    public async Task LintDirectory_递归收集_扩展名过滤()
    {
        var workspace = CreateTempDir();
        try
        {
            Directory.CreateDirectory(Path.Combine(workspace, "sub"));
            File.WriteAllText(Path.Combine(workspace, "a.cs"), "class A { void M( { }");
            File.WriteAllText(Path.Combine(workspace, "sub", "b.cs"), "class B { }");
            File.WriteAllText(Path.Combine(workspace, "c.py"), "x = ");
            File.WriteAllText(Path.Combine(workspace, "d.txt"), "text");

            var ctx = CreateContext(workspace);
            var result = await LintTools.LintDirectory(".", true, null, ctx, CancellationToken.None);

            var json = JsonSerializer.Serialize(result);
            using var doc = JsonDocument.Parse(json);
            var results = doc.RootElement.GetProperty("results");
            // a.cs、b.cs（编译级合并为 2 条目） + c.py = 3 条；d.txt 不支持跳过
            Assert.Equal(3, results.GetArrayLength());
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public async Task LintDirectory_仅检查指定扩展名()
    {
        var workspace = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(workspace, "a.cs"), "class A { }");
            File.WriteAllText(Path.Combine(workspace, "b.py"), "x = 1");
            var ctx = CreateContext(workspace);
            var result = await LintTools.LintDirectory(".", true, new List<string> { "py" }, ctx, CancellationToken.None);

            var json = JsonSerializer.Serialize(result);
            using var doc = JsonDocument.Parse(json);
            var results = doc.RootElement.GetProperty("results");
            Assert.Equal(1, results.GetArrayLength());
            Assert.Equal("python", results[0].GetProperty("language").GetString());
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public async Task LintDirectory_工作区外目录_返回错误()
    {
        var workspace = CreateTempDir();
        var outside = _fixture.CreateTempDir("ams-lint-outdir");
        try
        {
            var ctx = CreateContext(workspace);
            var result = await LintTools.LintDirectory(outside, true, null, ctx, CancellationToken.None);
            var tr = Assert.IsType<ToolResult>(result);
            Assert.Equal(ToolResultStatus.Error, tr.Status);
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    // ═══════════════════════════════════════════
    //  Role 白名单完整性（15 角色，防回归）
    // ═══════════════════════════════════════════

    public static TheoryData<string> LintRoles => new()
    {
        "CodeImplementationRole",
        "CodeAnalyzerRole",
        "GeneralBusinessRole",
        "GrillAlignerRole",
        "GrillAnswererRole",
        "ToolCreatorRole",
        "GodotOperatorRole",
        "PlannerExecutionRole",
        "PlannerVerificationRole",
        "TestPlannerBuildingRole",
        "TestPlannerVerificationRole",
        "LppReviewRole",
        "LppPlanningRole",
        "LppExecutionRole",
        "LppAftermathRole",
    };

    [Theory]
    [MemberData(nameof(LintRoles))]
    public void Role白名单_含linter工具(string roleId)
    {
        var roles = BuiltInDefinitions.GetAllRoles();
        var role = Assert.Single(roles, r => r.RoleId == roleId);
        Assert.NotNull(role.AllowedToolNames);
        Assert.Contains("lint_LintCode", role.AllowedToolNames);
        Assert.Contains("lint_LintDirectory", role.AllowedToolNames);
    }

    [Fact]
    public void EngineToolCatalog_lint包含LintTools()
    {
        var classes = EngineToolCatalog.GetClasses("lint");
        Assert.Contains(typeof(LintTools), classes);
    }
}
