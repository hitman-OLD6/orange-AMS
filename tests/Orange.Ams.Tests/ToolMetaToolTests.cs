using System.Text.Json;

using Orange.Ams;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 元工具（CreateTool / LoadToolPackage / loader 协议）测试——
/// 覆盖 ToolPackageStore（磁盘层）/ ScriptToolLoader（Roslyn 编译）/ CreateTool / LoadToolPackage 事务性重载 / DynamicToolModule 增强 / ToolPackageRegistry 扩展。
/// </summary>
[Collection("ams-tests")]
public class ToolMetaToolTests
{
    private readonly string _tempRoot;
    private readonly Agent _agent;

    public ToolMetaToolTests(TestTempDirFixture fixture)
    {
        // 静态注册表隔离
        ToolPackageRegistry.Clear();
        FrameworkTagRegistry.Clear();
        ToolLoaderRegistry.Clear();
        FrameworkTagRegistry.RegisterTags(new[] { "file-op", "demo-tag" });
        ToolLoaderRegistry.Register(ToolSourceType.Script, new ScriptToolLoader());
        ToolLoaderRegistry.Register(ToolSourceType.Assembly, new AssemblyToolLoader());

        // 磁盘层隔离（虚拟根下独立临时目录，集合结束统一清理）
        _tempRoot = fixture.CreateTempDir("ams-meta");
        ToolPackageStore.Configure(_tempRoot);

        _agent = TestAgentFactory.Create();
    }

    // ═══════ 源码样例 ═══════

    /// <summary>合法单工具源码：toolId = Echo。</summary>
    private static string EchoSource() => """
        using System;
        using Orange.Ams.Tools;

        namespace AmsUserTools;

        public static class MyTools
        {
            [ToolFunction("回显消息")]
            public static ToolResult Echo(ToolCallContext ctx, string message)
            {
                return ToolResult.Success(ctx.ToolCallId, System.Text.Json.JsonSerializer.Serialize(new { message }));
            }
        }
        """;

    /// <summary>含两个 [ToolFunction] 方法的源码（违反一个 .csx = 一个 tool）。</summary>
    private static string TwoToolsSource() => """
        using System;
        using Orange.Ams.Tools;

        namespace AmsUserTools;

        public static class MyTools
        {
            [ToolFunction("工具一")]
            public static ToolResult One(ToolCallContext ctx, string a) => ToolResult.Success(ctx.ToolCallId, "1");

            [ToolFunction("工具二")]
            public static ToolResult Two(ToolCallContext ctx, string b) => ToolResult.Success(ctx.ToolCallId, "2");
        }
        """;

    private static ToolCallContext Ctx(Agent agent, string packageId)
        => new("call-1", new Dictionary<string, object?> { ["packageId"] = packageId }, agent);

    // ═══════ ToolPackageStore（磁盘层）═══════

    [Fact]
    public void Store_SaveLoad_往返一致()
    {
        var manifest = new ToolPackageManifest
        {
            PackageId = "demo",
            Tags = new List<string> { "demo-tag" },
            Tools = new List<ToolManifestEntry>
            {
                new() { ToolId = "Echo", Description = "回显", SourceType = ToolSourceType.Script, Path = "Echo.csx" },
            },
        };
        ToolPackageStore.Save("demo", manifest);

        Assert.True(ToolPackageStore.Exists("demo"));
        var loaded = ToolPackageStore.Load("demo");
        Assert.NotNull(loaded);
        Assert.Equal("demo", loaded!.PackageId);
        Assert.Contains("demo-tag", loaded.Tags);
        var tool = Assert.Single(loaded.Tools);
        Assert.Equal("Echo", tool.ToolId);
        Assert.Equal(ToolSourceType.Script, tool.SourceType);
        Assert.Equal("Echo.csx", tool.Path);
    }

    [Fact]
    public void Store_损坏manifest_Load返回null()
    {
        Directory.CreateDirectory(ToolPackageStore.GetPackageDir("broken"));
        File.WriteAllText(ToolPackageStore.GetManifestPath("broken"), "{ not valid json ");
        Assert.Null(ToolPackageStore.Load("broken"));
    }

    [Fact]
    public void Store_包不存在_Load返回null()
    {
        Assert.Null(ToolPackageStore.Load("not-exists"));
    }

    [Fact]
    public void Store_ResolveSourcePath_防目录穿越()
    {
        Assert.Throws<InvalidOperationException>(() => ToolPackageStore.ResolveSourcePath("demo", "../evil.csx"));
        var ok = ToolPackageStore.ResolveSourcePath("demo", "Echo.csx");
        Assert.StartsWith(ToolPackageStore.GetPackageDir("demo"), ok);
    }

    [Fact]
    public void Store_ScanAndRegisterAll_默认注册包元数据()
    {
        var manifest = new ToolPackageManifest
        {
            PackageId = "demo",
            Tags = new List<string> { "demo-tag" },
            Tools = new List<ToolManifestEntry>
            {
                new() { ToolId = "Echo", Description = "回显", SourceType = ToolSourceType.Script, Path = "Echo.csx" },
            },
        };
        ToolPackageStore.Save("demo", manifest);

        ToolPackageStore.ScanAndRegisterAll();

        Assert.True(ToolPackageRegistry.IsPackageRegistered("demo"));
        Assert.NotNull(ToolPackageRegistry.GetToolMetadata("demo_Echo"));
        // 仅元数据层，未绑定执行逻辑
        Assert.False(ToolPackageRegistry.IsExecutable("demo_Echo"));
    }

    // ═══════ ScriptToolLoader ═══════

    [Fact]
    public async Task ScriptLoader_编译成功_产出可执行ToolFunction()
    {
        WritePackageWithTool("demo", "Echo", EchoSource());
        var metadata = new ToolMetadata("demo", "Echo", "回显消息", schema: null, ToolSourceType.Script, "Echo.csx");

        var fn = new ScriptToolLoader().Load(metadata);
        Assert.NotNull(fn);
        Assert.Equal("demo_Echo", fn!.Name);
        Assert.Equal("demo", fn.Package);
        Assert.Equal("Echo", fn.ToolId);

        // 可执行：参数注入正常
        var result = await fn.InvokeAsync(
            new ToolCallContext("call-1", new Dictionary<string, object?> { ["message"] = "hi" }, _agent),
            CancellationToken.None);
        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("hi", result.ResultJson);
    }

    [Fact]
    public void ScriptLoader_toolId与元数据不一致_抛ToolLoadException()
    {
        WritePackageWithTool("demo", "Echo", EchoSource());
        var metadata = new ToolMetadata("demo", "Other", "描述", schema: null, ToolSourceType.Script, "Echo.csx");
        Assert.Throws<ToolLoadException>(() => new ScriptToolLoader().Load(metadata));
    }

    [Fact]
    public void ScriptLoader_编译错误_抛ToolLoadException()
    {
        WritePackageWithTool("demo", "Bad", "this is not valid c# code");
        var metadata = new ToolMetadata("demo", "Bad", "描述", schema: null, ToolSourceType.Script, "Bad.csx");
        var ex = Assert.Throws<ToolLoadException>(() => new ScriptToolLoader().Load(metadata));
        Assert.Contains("编译失败", ex.Message);
    }

    // ═══════ CreateTool ═══════

    [Fact]
    public void CreateTool_新建包_落盘manifest与csx并注册元数据()
    {
        var result = PackageTools.CreateTool(Ctx(_agent, "demo"), "demo", "Echo", EchoSource(), "demo-tag");

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("\"status\":\"created\"", result.ResultJson);

        // 磁盘：manifest + csx
        Assert.True(File.Exists(Path.Combine(ToolPackageStore.GetPackageDir("demo"), "Echo.csx")));
        var manifest = ToolPackageStore.Load("demo");
        Assert.NotNull(manifest);
        Assert.Contains("demo-tag", manifest!.Tags);
        Assert.Contains(manifest.Tools, t => t.ToolId == "Echo" && t.Path == "Echo.csx" && t.SourceType == ToolSourceType.Script);

        // 注册表：元数据层已注册，未绑定执行逻辑（I5-c：注册由 LoadToolPackage 完成）
        Assert.True(ToolPackageRegistry.IsPackageRegistered("demo"));
        var metadata = ToolPackageRegistry.GetToolMetadata("demo_Echo");
        Assert.NotNull(metadata);
        Assert.Equal("回显消息", metadata!.Description); // 描述从源码 [ToolFunction] 提取
        Assert.False(ToolPackageRegistry.IsExecutable("demo_Echo"));
    }

    [Fact]
    public void CreateTool_追加第二个工具_不改变已有条目()
    {
        PackageTools.CreateTool(Ctx(_agent, "demo"), "demo", "Echo", EchoSource(), "demo-tag");
        var second = EchoSource().Replace("Echo", "Shout").Replace("回显消息", "大声回显");
        var result = PackageTools.CreateTool(Ctx(_agent, "demo"), "demo", "Shout", second);

        Assert.Equal(ToolResultStatus.Success, result.Status);
        var manifest = ToolPackageStore.Load("demo")!;
        Assert.Equal(2, manifest.Tools.Count);
        Assert.Contains(manifest.Tools, t => t.ToolId == "Echo");
        Assert.Contains(manifest.Tools, t => t.ToolId == "Shout");
    }

    [Fact]
    public void CreateTool_编译失败_零残留()
    {
        var result = PackageTools.CreateTool(Ctx(_agent, "demo"), "demo", "Bad", "not valid c#");

        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("编译错误", result.ErrorMessage);
        Assert.False(File.Exists(Path.Combine(ToolPackageStore.GetPackageDir("demo"), "Bad.csx")));
        Assert.Null(ToolPackageStore.Load("demo")); // 新建包失败 → 无 manifest
    }

    [Fact]
    public void CreateTool_已存在toolId_报错()
    {
        PackageTools.CreateTool(Ctx(_agent, "demo"), "demo", "Echo", EchoSource(), "demo-tag");
        var result = PackageTools.CreateTool(Ctx(_agent, "demo"), "demo", "Echo", EchoSource());
        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("已存在", result.ErrorMessage);
    }

    [Fact]
    public void CreateTool_toolId与脚本不一致_报错()
    {
        var result = PackageTools.CreateTool(Ctx(_agent, "demo"), "demo", "Other", EchoSource());
        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("不一致", result.ErrorMessage);
        Assert.False(File.Exists(Path.Combine(ToolPackageStore.GetPackageDir("demo"), "Other.csx")));
    }

    [Fact]
    public void CreateTool_多方法_报错()
    {
        var result = PackageTools.CreateTool(Ctx(_agent, "demo"), "demo", "One", TwoToolsSource());
        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("恰一个", result.ErrorMessage);
    }

    [Fact]
    public void CreateTool_新建包标签未注册_拒绝()
    {
        var result = PackageTools.CreateTool(Ctx(_agent, "demo"), "demo", "Echo", EchoSource(), "unregistered-tag");
        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("未注册", result.ErrorMessage);
        Assert.False(ToolPackageRegistry.IsPackageRegistered("demo"));
    }

    // ═══════ LoadToolPackage（事务性重载）═══════

    [Fact]
    public async Task LoadToolPackage_成功加载_注册并可见()
    {
        PackageTools.CreateTool(Ctx(_agent, "demo"), "demo", "Echo", EchoSource(), "demo-tag");
        var result = PackageTools.LoadToolPackage(Ctx(_agent, "demo"), "demo");

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("\"loaded\":1", result.ResultJson);

        // 已注册到 DynamicToolModule（provider）
        var module = _agent.GetModule<DynamicToolModule>();
        Assert.NotNull(module);
        var fn = module!.GetTool("demo_Echo");
        Assert.NotNull(fn);

        // 加载即可见（I7）：DynamicToolModule 贡献可见性
        var visible = _agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();
        Assert.Contains(visible, t => t.Name == "demo_Echo");

        // 注册表绑定状态同步（I6-a）
        Assert.True(ToolPackageRegistry.IsExecutable("demo_Echo"));

        // 可执行
        var exec = await fn!.InvokeAsync(
            new ToolCallContext("call-2", new Dictionary<string, object?> { ["message"] = "hello" }, _agent),
            CancellationToken.None);
        Assert.Equal(ToolResultStatus.Success, exec.Status);
        Assert.Contains("hello", exec.ResultJson);
    }

    [Fact]
    public async Task LoadToolPackage_重载成功_替换为新版本()
    {
        PackageTools.CreateTool(Ctx(_agent, "demo"), "demo", "Echo", EchoSource(), "demo-tag");
        PackageTools.LoadToolPackage(Ctx(_agent, "demo"), "demo");

        // 编辑 .csx（硬盘编辑路径）：实现改为大写回显
        var newSource = EchoSource().Replace("new { message }", "new { message = message.ToUpperInvariant() }");
        File.WriteAllText(Path.Combine(ToolPackageStore.GetPackageDir("demo"), "Echo.csx"), newSource);

        var result = PackageTools.LoadToolPackage(Ctx(_agent, "demo"), "demo");
        Assert.Equal(ToolResultStatus.Success, result.Status);

        var module = _agent.GetModule<DynamicToolModule>()!;
        var exec = await module.GetTool("demo_Echo")!.InvokeAsync(
            new ToolCallContext("call-3", new Dictionary<string, object?> { ["message"] = "abc" }, _agent),
            CancellationToken.None);
        Assert.Equal(ToolResultStatus.Success, exec.Status);
        Assert.Contains("ABC", exec.ResultJson); // 新版本生效（重编译）
    }

    [Fact]
    public async Task LoadToolPackage_失败_整体中止保留旧版()
    {
        PackageTools.CreateTool(Ctx(_agent, "demo"), "demo", "Echo", EchoSource(), "demo-tag");
        PackageTools.LoadToolPackage(Ctx(_agent, "demo"), "demo");

        // 破坏 .csx → 重载失败 → 整体中止，保留旧版
        File.WriteAllText(Path.Combine(ToolPackageStore.GetPackageDir("demo"), "Echo.csx"), "not valid c#");

        var result = PackageTools.LoadToolPackage(Ctx(_agent, "demo"), "demo");
        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("aborted", result.ErrorMessage);
        Assert.Contains("编译失败", result.ErrorMessage);

        // 旧版仍可用
        var module = _agent.GetModule<DynamicToolModule>()!;
        var exec = await module.GetTool("demo_Echo")!.InvokeAsync(
            new ToolCallContext("call-4", new Dictionary<string, object?> { ["message"] = "still-old" }, _agent),
            CancellationToken.None);
        Assert.Equal(ToolResultStatus.Success, exec.Status);
        Assert.Contains("still-old", exec.ResultJson);
    }

    [Fact]
    public void LoadToolPackage_包不在磁盘_aborted()
    {
        var result = PackageTools.LoadToolPackage(Ctx(_agent, "missing"), "missing");
        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("不存在或 manifest 损坏", result.ErrorMessage);
    }

    // ═══════ DynamicToolModule 增强 ═══════

    [Fact]
    public void DynamicToolModule_ReplacePackage_卸载旧包注册新包()
    {
        var module = new DynamicToolModule();
        var session1 = new PackageLoadSession();
        var tool1 = new ToolFunctionFromDelegate("demo", "T1", "d", new List<ToolParameter>(), typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, "\"v1\"")));
        module.ReplacePackage("demo", new[] { tool1 }, session1);

        Assert.True(module.IsPackageLoaded("demo"));
        Assert.Equal(new[] { "demo_T1" }, module.GetPackageToolNames("demo"));

        var session2 = new PackageLoadSession();
        var tool2 = new ToolFunctionFromDelegate("demo", "T1", "d", new List<ToolParameter>(), typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, "\"v2\"")));
        module.ReplacePackage("demo", new[] { tool2 }, session2);

        Assert.True(module.IsPackageLoaded("demo"));
        Assert.Single(module.GetAllTools());
        Assert.NotNull(module.GetTool("demo_T1"));

        // 卸载
        Assert.True(module.UnloadPackage("demo"));
        Assert.Empty(module.GetAllTools());
        Assert.False(module.IsPackageLoaded("demo"));
        Assert.False(module.UnloadPackage("demo")); // 幂等
    }

    [Fact]
    public void DynamicToolModule_可见性_加载即可见()
    {
        var module = new DynamicToolModule();
        var session = new PackageLoadSession();
        var tool = new ToolFunctionFromDelegate("demo", "T1", "d", new List<ToolParameter>(), typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, "\"ok\"")));
        module.ReplacePackage("demo", new[] { tool }, session);

        Assert.Contains("demo_T1", module.GetVisibleTools());
        Assert.Empty(module.GetExcludedTools());
    }

    // ═══════ ToolPackageRegistry 扩展 ═══════

    [Fact]
    public void Registry_ReplacePackage_替换元数据并清理旧绑定()
    {
        FrameworkTagRegistry.RegisterTags(new[] { "demo-tag" });
        ToolPackageRegistry.RegisterPackage("demo", new[] { "demo-tag" }, new[] { MetadataOf("demo", "T1") });
        var oldTool = new ToolFunctionFromDelegate("demo", "T1", "d", new List<ToolParameter>(), typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, "\"ok\"")));
        ToolPackageRegistry.BindExecutable("demo_T1", oldTool);
        Assert.True(ToolPackageRegistry.IsExecutable("demo_T1"));

        // 替换：新元数据 + 旧绑定清理
        ToolPackageRegistry.ReplacePackage("demo", new[] { "demo-tag" }, new[] { MetadataOf("demo", "T2") });
        Assert.False(ToolPackageRegistry.IsExecutable("demo_T1"));
        Assert.True(ToolPackageRegistry.IsPackageRegistered("demo"));
        Assert.Equal(new[] { "demo_T2" }, ToolPackageRegistry.GetPackageToolNames("demo"));
        Assert.Null(ToolPackageRegistry.GetToolMetadata("demo_T1"));
    }

    [Fact]
    public void Registry_AddToolToPackage_追加工具()
    {
        FrameworkTagRegistry.RegisterTags(new[] { "demo-tag" });
        ToolPackageRegistry.RegisterPackage("demo", new[] { "demo-tag" }, new[] { MetadataOf("demo", "T1") });
        ToolPackageRegistry.AddToolToPackage("demo", MetadataOf("demo", "T2"));

        Assert.Contains("demo_T1", ToolPackageRegistry.GetPackageToolNames("demo"));
        Assert.Contains("demo_T2", ToolPackageRegistry.GetPackageToolNames("demo"));
        Assert.Throws<InvalidOperationException>(() => ToolPackageRegistry.AddToolToPackage("demo", MetadataOf("demo", "T1")));
        Assert.Throws<InvalidOperationException>(() => ToolPackageRegistry.AddToolToPackage("not-exists", MetadataOf("demo", "T3")));
    }

    // ═══════ ListToolPackages（查看工具，Q21）═══════

    [Fact]
    public void ListToolPackages_返回全部已注册包()
    {
        ToolPackageRegistry.RegisterPackage("pkgA", new[] { "demo-tag" }, new[] { MetadataOf("pkgA", "T1") });
        ToolPackageRegistry.RegisterPackage("pkgB", Array.Empty<string>(), new[] { MetadataOf("pkgB", "X1"), MetadataOf("pkgB", "X2") });

        var result = PackageTools.ListToolPackages(new ToolCallContext("call-1", new Dictionary<string, object?>(), _agent));

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("\"total\":2", result.ResultJson);
        Assert.Contains("\"packageId\":\"pkgA\"", result.ResultJson);
        Assert.Contains("\"packageId\":\"pkgB\"", result.ResultJson);
        Assert.Contains("\"pkgA_T1\"", result.ResultJson);
        Assert.Contains("\"pkgB_X1\"", result.ResultJson);
        Assert.Contains("\"pkgB_X2\"", result.ResultJson);
        // 标签随包返回
        Assert.Contains("\"demo-tag\"", result.ResultJson);
    }

    [Fact]
    public void ListToolPackages_无包_返回空列表()
    {
        var result = PackageTools.ListToolPackages(new ToolCallContext("call-1", new Dictionary<string, object?>(), _agent));
        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Contains("\"total\":0", result.ResultJson);
    }

    // ═══════ 辅助 ═══════

    private void WritePackageWithTool(string packageId, string toolId, string source)
    {
        Directory.CreateDirectory(ToolPackageStore.GetPackageDir(packageId));
        File.WriteAllText(Path.Combine(ToolPackageStore.GetPackageDir(packageId), $"{toolId}.csx"), source);
        ToolPackageStore.Save(packageId, new ToolPackageManifest
        {
            PackageId = packageId,
            Tags = new List<string> { "demo-tag" },
            Tools = new List<ToolManifestEntry>
            {
                new() { ToolId = toolId, Description = "描述", SourceType = ToolSourceType.Script, Path = $"{toolId}.csx" },
            },
        });
    }

    private static ToolMetadata MetadataOf(string package, string toolId)
        => new(package, toolId, "desc", JsonDocument.Parse("{}").RootElement, ToolSourceType.Reflection);
}
