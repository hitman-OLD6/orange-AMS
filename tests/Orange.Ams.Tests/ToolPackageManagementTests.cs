using System.Text.Json;

using Orange.Ams;
using Orange.Ams.Modules;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 工具包管理（Tool Package Management）测试——覆盖 S1-S6 的验收点：
/// ToolFunction 全名 / ToolPackageRegistry 两段式 / [ToolPackage] 扫描链 / 标签可见性 / FrameworkTagRegistry / ScanPackage / loader 骨架。
/// </summary>
public class ToolPackageManagementTests
{
    public ToolPackageManagementTests()
    {
        // 静态注册表隔离
        ToolPackageRegistry.Clear();
        FrameworkTagRegistry.Clear();
        ToolLoaderRegistry.Clear();
    }

    // ═══════ S1: ToolFunction 全名 ═══════

    [Fact]
    public void ToolFunction_全名_包名下划线toolId()
    {
        var tool = CreateTool("test", "echo");
        Assert.Equal("test_echo", tool.Name);
        Assert.Equal("test", tool.Package);
        Assert.Equal("echo", tool.ToolId);
    }

    [Fact]
    public void ToolFunction_包名含下划线_构造抛异常()
    {
        // 分隔符为 '_'：包名禁止含 '_'（切分无歧义），toolID 仍风格自由
        Assert.Throws<ArgumentException>(() => CreateTool("a_b", "echo"));
    }

    [Fact]
    public void ToolFunction_工具ID风格自由_支持下划线()
    {
        var tool = CreateTool("test", "get_list_async");
        Assert.Equal("test_get_list_async", tool.Name);
    }

    // ═══════ S2/S4: ToolPackageRegistry 两段式 ═══════

    [Fact]
    public void RegisterPackage_元数据注册后工具不可用_BindExecutable后可执行()
    {
        FrameworkTagRegistry.RegisterTag("demo-tag");
        var metadata = Metadata("demo", "t1");
        ToolPackageRegistry.RegisterPackage("demo", new[] { "demo-tag" }, new[] { metadata });

        // 层1：元数据已注册，但工具不可用
        Assert.True(ToolPackageRegistry.IsPackageRegistered("demo"));
        Assert.NotNull(ToolPackageRegistry.GetToolMetadata("demo_t1"));
        Assert.False(ToolPackageRegistry.IsExecutable("demo_t1"));

        // 层2：绑定执行逻辑后可用
        var tool = CreateTool("demo", "t1");
        ToolPackageRegistry.BindExecutable("demo_t1", tool);
        Assert.True(ToolPackageRegistry.IsExecutable("demo_t1"));
    }

    [Fact]
    public void RegisterPackage_标签未注册_拒绝注册包()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => ToolPackageRegistry.RegisterPackage("demo", new[] { "unregistered-tag" }, new[] { Metadata("demo", "t1") }));
        Assert.Contains("未注册标签", ex.Message);
    }

    [Fact]
    public void RegisterPackage_包名含下划线_抛异常()
    {
        FrameworkTagRegistry.RegisterTag("demo-tag");
        Assert.Throws<ArgumentException>(
            () => ToolPackageRegistry.RegisterPackage("a_b", new[] { "demo-tag" }, new[] { Metadata("a_b", "t1") }));
    }

    [Fact]
    public void RegisterPackage_工具包名与注册包不一致_抛异常()
    {
        FrameworkTagRegistry.RegisterTag("demo-tag");
        var mismatched = Metadata("other", "t1");
        Assert.Throws<InvalidOperationException>(
            () => ToolPackageRegistry.RegisterPackage("demo", new[] { "demo-tag" }, new[] { mismatched }));
    }

    [Fact]
    public void BindExecutable_全名不匹配_抛异常()
    {
        FrameworkTagRegistry.RegisterTag("demo-tag");
        ToolPackageRegistry.RegisterPackage("demo", new[] { "demo-tag" }, new[] { Metadata("demo", "t1") });
        var tool = CreateTool("demo", "t2");
        Assert.Throws<InvalidOperationException>(() => ToolPackageRegistry.BindExecutable("demo_t1", tool));
    }

    [Fact]
    public void GetPackageToolNames_返回包内全部工具全名()
    {
        FrameworkTagRegistry.RegisterTag("demo-tag");
        ToolPackageRegistry.RegisterPackage("demo", new[] { "demo-tag" }, new[] { Metadata("demo", "t1"), Metadata("demo", "t2") });
        var names = ToolPackageRegistry.GetPackageToolNames("demo");
        Assert.Contains("demo_t1", names);
        Assert.Contains("demo_t2", names);
    }

    // ═══════ S2: loader 骨架 ═══════

    [Fact]
    public void ToolMetadata_Load_未注册loader_返回null()
    {
        // registry 空（本次 loader 空实现）
        Assert.Null(ToolLoaderRegistry.Get(ToolSourceType.Script));
        Assert.Null(Metadata("demo", "t1").Load());
    }

    [Fact]
    public void ToolLoaderRegistry_重复注册_抛异常()
    {
        var loader = new TestLoader();
        ToolLoaderRegistry.Register(ToolSourceType.Script, loader);
        Assert.Throws<InvalidOperationException>(() => ToolLoaderRegistry.Register(ToolSourceType.Script, new TestLoader()));
        Assert.Same(loader, ToolLoaderRegistry.Get(ToolSourceType.Script));
    }

    // ═══════ S3: [ToolPackage] 扫描链 ═══════

    [Fact]
    public void ScanType_有包声明_双产出ToolFunction与ToolMetadata()
    {
        var tools = new List<ToolFunction>();
        var metadata = new List<ToolMetadata>();
        var scanner = new ToolReflectionScanner(tools.Add, registerMetadata: metadata.Add);

        scanner.ScanType(typeof(PackageTools)); // [ToolPackage("package")]（ADR 0041：ams 拆分为细粒度包）

        Assert.NotEmpty(tools);
        Assert.All(tools, t => Assert.Equal("package", t.Package));
        Assert.All(metadata, m => Assert.Equal("package", m.Package));
        Assert.Equal(tools.Count, metadata.Count);
        Assert.Contains(tools, t => t.Name == "package_LoadToolPackage");
    }

    [Fact]
    public void ScanType_无包声明_仅产出ToolFunction不产出元数据()
    {
        var tools = new List<ToolFunction>();
        var metadata = new List<ToolMetadata>();
        var scanner = new ToolReflectionScanner(tools.Add, defaultPackage: "test", registerMetadata: metadata.Add);

        scanner.ScanType(typeof(TestHelpers.NoPackageClass)); // 无 [ToolPackage]，用默认包

        Assert.NotEmpty(tools);
        Assert.All(tools, t => Assert.Equal("test", t.Package));
        Assert.Empty(metadata);
    }

    [Fact]
    public void ScanType_无包声明且无默认包_抛异常()
    {
        var scanner = new ToolReflectionScanner(_ => { });
        Assert.Throws<InvalidOperationException>(() => scanner.ScanType(typeof(TestHelpers.NoPackageClass)));
    }

    // ═══════ S5: 标签可见性 ═══════

    [Fact]
    public void Role声明标签_匹配包标签_自动获得包内全部工具可见性()
    {
        FrameworkTagRegistry.RegisterTags(new[] { "demo-tag", "other-tag" });
        ToolPackageRegistry.RegisterPackage("demo", new[] { "demo-tag" }, new[] { Metadata("demo", "t1"), Metadata("demo", "t2") });

        var registry = new ToolRegistryModule();
        registry.Register(CreateTool("demo", "t1"));
        registry.Register(CreateTool("demo", "t2"));
        registry.Register(CreateTool("test", "outside"));

        // Role 声明 demo-tag（不引用包名），自动获得 demo 包全部工具可见性
        var role = new RoleModule("test-role", "Test", "prompt",
            new HashSet<string>(), new HashSet<string>(),
            allowedTags: new HashSet<string> { "demo-tag" });
        registry.RegisterVisibilityContributor(role);

        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();

        Assert.Contains(visible, t => t.Name == "demo_t1");
        Assert.Contains(visible, t => t.Name == "demo_t2");
        Assert.DoesNotContain(visible, t => t.Name == "test_outside");
    }

    [Fact]
    public void Role标签与白名单_并集叠加()
    {
        FrameworkTagRegistry.RegisterTags(new[] { "demo-tag" });
        ToolPackageRegistry.RegisterPackage("demo", new[] { "demo-tag" }, new[] { Metadata("demo", "t1") });

        var registry = new ToolRegistryModule();
        registry.Register(CreateTool("demo", "t1"));
        registry.Register(CreateTool("test", "t2"));

        // 白名单（test.t2）+ 标签展开（demo.t1）并集
        var role = new RoleModule("test-role", "Test", "prompt",
            new HashSet<string>(), new HashSet<string> { "test_t2" },
            allowedTags: new HashSet<string> { "demo-tag" });
        registry.RegisterVisibilityContributor(role);

        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var visible = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();

        Assert.Contains(visible, t => t.Name == "demo_t1");
        Assert.Contains(visible, t => t.Name == "test_t2");
    }

    [Fact]
    public void FrameworkTagRegistry_标签须先注册()
    {
        Assert.False(FrameworkTagRegistry.IsValidTag("unknown"));
        FrameworkTagRegistry.RegisterTag("known");
        Assert.True(FrameworkTagRegistry.IsValidTag("known"));
    }

    // ═══════ S6: ScanPackage ═══════

    [Fact]
    public void ScanPackage_遍历包元数据_loader空实现_返回统计0()
    {
        FrameworkTagRegistry.RegisterTag("demo-tag");
        ToolPackageRegistry.RegisterPackage("demo", new[] { "demo-tag" }, new[] { Metadata("demo", "t1"), Metadata("demo", "t2") });

        var module = new DynamicToolModule();
        var (total, loaded) = module.ScanPackage("demo");

        Assert.Equal(2, total);   // 遍历包内全部 tool 元数据
        Assert.Equal(0, loaded);  // loader 空实现 → 无加载
    }

    [Fact]
    public void ScanPackage_包未注册_抛异常()
    {
        var module = new DynamicToolModule();
        Assert.Throws<InvalidOperationException>(() => module.ScanPackage("not-exists"));
    }

    [Fact]
    public void LoadToolPackage_包不在磁盘_返回aborted错误()
    {
        // 重写后 LoadToolPackage 从磁盘加载（事务性）：包仅内存注册但磁盘 .ams/packages/demo 不存在 → aborted
        FrameworkTagRegistry.RegisterTags(new[] { "package" });
        ToolPackageRegistry.RegisterPackage("demo", new[] { "package" }, new[] { Metadata("demo", "t1") });

        var registry = new ToolRegistryModule();
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var context = new ToolCallContext("call-1", new Dictionary<string, object?> { ["packageId"] = "demo" }, agent);

        var result = PackageTools.LoadToolPackage(context, "demo");
        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("aborted", result.ErrorMessage);
        Assert.Contains("不存在或 manifest 损坏", result.ErrorMessage);
    }

    // ═══════ 工具方法（工厂）═══════

    private static ToolFunction CreateTool(string package, string toolId)
    {
        return new ToolFunctionFromDelegate(
            package, toolId, "desc", new List<ToolParameter>(), typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, "\"ok\"")));
    }

    private static ToolMetadata Metadata(string package, string toolId)
    {
        return new ToolMetadata(package, toolId, "desc", JsonDocument.Parse("{}").RootElement, ToolSourceType.Reflection);
    }

    /// <summary>测试 loader（Script 类型，供注册/分发测试）。</summary>
    private sealed class TestLoader : IToolLoader
    {
        public ToolFunction? Load(ToolMetadata metadata, PackageLoadSession? session = null) => null;
    }
}
