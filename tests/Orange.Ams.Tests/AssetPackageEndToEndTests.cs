using System.Text.Json;

using Orange.Ams.Assets;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 资产包端到端测试（part6-asset-packages 阶段 2）。
/// 覆盖：资产包定义加载（Role/委托/汇报 + 同 ID 后加载覆盖）、资产包 prompts 片段注册与角色填充（覆盖版本片段）、
/// 引擎工具包声明（tools:["basis"]）绑定、动态工具包声明（tools:["my-tools"]，csx 包）编译+注册+层2 绑定、
/// Reload 重绑定（新 EnabledToolPackages 生效 / 卸载业务工具移除 / 机制必需保留）、已创建 agent 快照隔离。
/// </summary>
[Collection("ams-tests")]
public class AssetPackageEndToEndTests
{
    private readonly string _root;

    public AssetPackageEndToEndTests(TestTempDirFixture fixture)
    {
        _root = fixture.CreateTempDir("ams-assetpkg");
        ToolPackageRegistry.Clear();
        FrameworkTagRegistry.Clear();
        ToolLoaderRegistry.Clear();
        FrameworkToolRegistry.Clear();
        ToolBindingService.UnloadDynamicSessions(Array.Empty<string>());
    }

    // ═══════════════ 工具方法 ═══════════════

    private string CreateAsset(string kind, string id, string version,
        string[]? roles = null, string[]? reports = null, string[]? delegations = null,
        string[]? tools = null, string[]? prompts = null)
    {
        var kindDir = kind == "version" ? "versions" : "packages";
        var dir = Path.Combine(_root, ".ams", kindDir, id);
        Directory.CreateDirectory(dir);
        var manifest = new AssetManifest
        {
            Id = id,
            Kind = kind,
            Version = version,
            Roles = roles?.ToList() ?? new(),
            Reports = reports?.ToList() ?? new(),
            Delegations = delegations?.ToList() ?? new(),
            Tools = tools?.ToList() ?? new(),
            Prompts = prompts?.ToList() ?? new(),
        };
        WriteJson(Path.Combine(dir, "manifest.json"), manifest);
        return dir;
    }

    private static void WriteJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(value, DefinitionsJsonOptions.Options));
    }

    private static void WriteFragment(string path, string id, string content)
        => WriteJson(path, new PromptFragmentFile
        {
            Id = id,
            Name = id,
            Versions = { new FragmentVersion { Version = "1.0.0", Content = content } },
        });

    /// <summary>构造临时动态工具包（.ams/packages/&lt;id&gt;/package.json + &lt;toolId&gt;.csx）。</summary>
    private static void CreateDynamicToolPackage(string root, string packageId, string toolId, string source)
    {
        var dir = Path.Combine(root, ".ams", "packages", packageId);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, toolId + ".csx"), source);
        var manifest = new ToolPackageManifest
        {
            PackageId = packageId,
            Tags = new List<string>(),
            Tools = new List<ToolManifestEntry>
            {
                new() { ToolId = toolId, Description = "测试动态工具", SourceType = ToolSourceType.Script, Path = toolId + ".csx" },
            },
        };
        WriteJson(Path.Combine(dir, ToolPackageStore.ManifestFileName), manifest);
    }

    /// <summary>初始化 AssetManager + 工具包磁盘层（ToolPackageStore/loader）。</summary>
    private static AssetManager Init(string root, bool strict = false)
    {
        ToolPackageStore.Configure(root);
        ToolLoaderRegistry.Clear();
        ToolLoaderRegistry.Register(ToolSourceType.Script, new ScriptToolLoader());
        ToolLoaderRegistry.Register(ToolSourceType.Assembly, new AssemblyToolLoader());
        var mgr = new AssetManager();
        mgr.Initialize(new AssetManagerOptions
        {
            WorkspaceRoot = root,
            StrictAssetMode = strict,
            AssetRegistryPath = ".ams/asset-registry.json",
        });
        return mgr;
    }

    /// <summary>注册框架级工具（模拟 OrangeApp.Initialize 5.2）：机制必需 + 业务工具层1元数据。</summary>
    private static void RegisterFrameworkTools()
    {
        // ADR 0041：注册全部引擎包 tag（业务元数据注册按包 tag 校验）+ 机制必需包 tag
        FrameworkTagRegistry.RegisterTags(
            EngineToolCatalog.Packages.Keys.Concat(new[] { "delegation", "internal-delegation" }));
        var essentialMetadata = new List<ToolMetadata>();
        var scanner = new ToolReflectionScanner(FrameworkToolRegistry.Register, registerMetadata: m => essentialMetadata.Add(m));
        scanner.ScanType(typeof(DelegationTools));
        scanner.ScanType(typeof(InternalDelegationTriggerTools));
        foreach (var group in essentialMetadata.GroupBy(m => m.Package))
            ToolPackageRegistry.RegisterPackage(group.Key, new[] { group.Key }, group);
        foreach (var metadata in essentialMetadata)
        {
            if (FrameworkToolRegistry.Get(metadata.FullName) is { } fn)
                ToolPackageRegistry.BindExecutable(metadata.FullName, fn);
        }
        var businessMetadata = new List<ToolMetadata>();
        var businessScanner = new ToolReflectionScanner(_ => { }, registerMetadata: m => businessMetadata.Add(m));
        foreach (var type in EngineToolCatalog.GetAllClasses())
            businessScanner.ScanType(type);
        foreach (var group in businessMetadata.GroupBy(m => m.Package))
        {
            if (ToolPackageRegistry.IsPackageRegistered(group.Key))
            {
                foreach (var metadata in group)
                    ToolPackageRegistry.AddToolToPackage(group.Key, metadata);
            }
            else
            {
                ToolPackageRegistry.RegisterPackage(group.Key, new[] { group.Key }, group);
            }
        }
    }

    /// <summary>csx 动态工具源码（toolId = Echo）。</summary>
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

    // ═══════════════ 定义加载 + 后加载覆盖 ═══════════════

    [Fact]
    public void PackageDefinitions_LoadedAndOverrideVersion()
    {
        var vdir = CreateAsset("version", "v1", "1.0",
            roles: new[] { "SharedRole" }, delegations: new[] { "VOnlyDel" }, reports: new[] { "VOnlyReport" });
        WriteJson(Path.Combine(vdir, "roles", "SharedRole.json"), new RoleDefinition { RoleId = "SharedRole", Name = "V 版" });
        WriteJson(Path.Combine(vdir, "delegations", "VOnlyDel.json"), new DelegationDefinition
        {
            TypeId = "VOnlyDel", Name = "版本委托",
            BackendDefinitionId = "SubAgentBackend",
            BackendConfigJson = new System.Text.Json.Nodes.JsonObject { ["boundRoleId"] = "SharedRole" },
            ReportDefinitionIds = new() { "VOnlyReport" },
        });
        WriteJson(Path.Combine(vdir, "reports", "VOnlyReport.json"), new ReportDefinition { TypeId = "VOnlyReport", Name = "版本汇报" });

        var pdir = CreateAsset("package", "p1", "1.0",
            roles: new[] { "SharedRole", "PkgRole" }, delegations: new[] { "PkgDel" }, reports: new[] { "PkgReport" });
        WriteJson(Path.Combine(pdir, "roles", "SharedRole.json"), new RoleDefinition { RoleId = "SharedRole", Name = "P 版" });
        WriteJson(Path.Combine(pdir, "roles", "PkgRole.json"), new RoleDefinition { RoleId = "PkgRole", Name = "包角色" });
        WriteJson(Path.Combine(pdir, "delegations", "PkgDel.json"), new DelegationDefinition
        {
            TypeId = "PkgDel", Name = "包委托",
            BackendDefinitionId = "SubAgentBackend",
            BackendConfigJson = new System.Text.Json.Nodes.JsonObject { ["boundRoleId"] = "PkgRole" },
            ReportDefinitionIds = new() { "PkgReport" },
        });
        WriteJson(Path.Combine(pdir, "reports", "PkgReport.json"), new ReportDefinition { TypeId = "PkgReport", Name = "包汇报" });

        var registry = new AssetRegistryFile { Packages = new() { "p1" } };
        registry.Save(Path.Combine(_root, ".ams", "asset-registry.json"));

        Init(_root);

        Assert.Equal("P 版", RoleDefinitionRegistry.Get("SharedRole")!.Name); // 后加载覆盖版本同 ID
        Assert.NotNull(RoleDefinitionRegistry.Get("PkgRole"));
        Assert.NotNull(ReportDefinitionRegistry.Get("PkgReport"));
        Assert.NotNull(DelegationTypeRegistry.Get("PkgDel"));
    }

    // ═══════════════ prompts 片段注册 + 角色填充（覆盖版本片段）═══════════════

    [Fact]
    public void PackagePrompts_OverrideVersionFragment_AndFillRole()
    {
        var vdir = CreateAsset("version", "v1", "1.0", roles: new[] { "R" }, prompts: new[] { "sharedFrag" });
        WriteJson(Path.Combine(vdir, "roles", "R.json"), new RoleDefinition
        {
            RoleId = "R", Name = "角色",
            PromptFragmentId = "sharedFrag",
            PromptText = "INLINE",
        });
        WriteFragment(Path.Combine(vdir, "prompts", "sharedFrag.json"), "sharedFrag", "VERSION-FRAG");

        var pdir = CreateAsset("package", "p1", "1.0", prompts: new[] { "sharedFrag" });
        WriteFragment(Path.Combine(pdir, "prompts", "sharedFrag.json"), "sharedFrag", "PACKAGE-FRAG");

        var registry = new AssetRegistryFile { Packages = new() { "p1" } };
        registry.Save(Path.Combine(_root, ".ams", "asset-registry.json"));

        Init(_root);

        // 资产包片段后注册覆盖版本片段 → 角色 PromptText 从资产包片段填充（非内联兜底）
        Assert.Equal("PACKAGE-FRAG", RoleDefinitionRegistry.Get("R")!.PromptText);
    }

    // ═══════════════ 引擎工具包声明绑定 ═══════════════

    [Fact]
    public void EngineToolPackage_Declared_BindsToFrameworkRegistry()
    {
        CreateAsset("version", "v1", "1.0", tools: new[] { "workspace" });
        var mgr = Init(_root);
        RegisterFrameworkTools();

        Assert.Equal(new[] { "workspace" }, mgr.EnabledToolPackages);
        var warnings = new List<string>();
        var (engine, dynamic, skipped) = ToolBindingService.BindEnabledPackages(mgr.EnabledToolPackages, warnings);

        Assert.Equal(1, engine);
        Assert.Equal(0, dynamic);
        Assert.Equal(0, skipped);
        Assert.Empty(warnings);
        Assert.NotNull(FrameworkToolRegistry.Get("workspace_GetCurrentTime"));
        Assert.True(ToolPackageRegistry.IsExecutable("workspace_GetCurrentTime"));
    }

    [Fact]
    public void EngineToolPackage_Unknown_WarnsAndSkips()
    {
        CreateAsset("version", "v1", "1.0", tools: new[] { "ghost" });
        var mgr = Init(_root);
        RegisterFrameworkTools();

        var warnings = new List<string>();
        var (engine, dynamic, skipped) = ToolBindingService.BindEnabledPackages(mgr.EnabledToolPackages, warnings);

        Assert.Equal(0, engine);
        Assert.Equal(0, dynamic);
        Assert.Equal(1, skipped);
        Assert.Contains(warnings, w => w.Contains("ghost"));
    }

    // ═══════════════ 动态工具包声明绑定（csx 包）═══════════════

    [Fact]
    public void DynamicToolPackage_Declared_CompilesRegistersAndBindsLayer2()
    {
        CreateDynamicToolPackage(_root, "my-tools", "Echo", EchoSource());
        CreateAsset("version", "v1", "1.0", tools: new[] { "my-tools" });
        var mgr = Init(_root);
        RegisterFrameworkTools();

        var warnings = new List<string>();
        var (engine, dynamic, skipped) = ToolBindingService.BindEnabledPackages(mgr.EnabledToolPackages, warnings);

        Assert.Equal(0, engine);
        Assert.Equal(1, dynamic);
        Assert.Equal(0, skipped);
        Assert.Empty(warnings);
        // 编译 + 注册到 FrameworkToolRegistry + 层2 绑定
        Assert.NotNull(FrameworkToolRegistry.Get("my-tools_Echo"));
        Assert.True(ToolPackageRegistry.IsExecutable("my-tools_Echo"));
        Assert.NotNull(ToolPackageRegistry.GetToolMetadata("my-tools_Echo"));
    }

    // ═══════════════ Reload 重绑定（EnabledToolPackages 生效/卸载移除/机制必需保留）═══════════════

    [Fact]
    public void ReloadRebind_NewPackageTakesEffect_UnloadRemovesBusiness_KeepsEssential()
    {
        // 初始：版本 v1 声明 workspace；加载动态工具包 my-tools 供资产包 p1 声明
        CreateDynamicToolPackage(_root, "my-tools", "Echo", EchoSource());
        CreateAsset("version", "v1", "1.0", tools: new[] { "workspace" });
        CreateAsset("package", "p1", "1.0", tools: new[] { "my-tools" });

        var mgr = Init(_root);
        RegisterFrameworkTools();
        var warnings = new List<string>();
        ToolBindingService.BindEnabledPackages(mgr.EnabledToolPackages, warnings);

        // 快照隔离：Reload 前创建的 agent 工具池在重绑定后不变
        var agentRegistry = new ToolRegistryModule();
        var agent = TestAgentFactory.CreateWithToolRegistry(agentRegistry);
        agent.ToolRegistry!.LoadFrameworkTools();
        Assert.Contains(agent.ToolRegistry.GetAll(), t => t.Name == "workspace_GetCurrentTime");
        Assert.DoesNotContain(agent.ToolRegistry.GetAll(), t => t.Name == "my-tools_Echo");

        // 加载资产包 p1 → Reload → 新 EnabledToolPackages 生效（basis + my-tools）
        Assert.True(mgr.LoadPackage("p1").Succeeded);
        Assert.Equal(new[] { "workspace", "my-tools" }, mgr.EnabledToolPackages);
        ToolBindingService.Rebind(mgr.EnabledToolPackages, warnings);
        Assert.NotNull(FrameworkToolRegistry.Get("my-tools_Echo"));
        Assert.NotNull(FrameworkToolRegistry.Get("workspace_GetCurrentTime"));

        // 卸载资产包 p1 → Reload → 业务工具移除（机制必需保留）
        Assert.True(mgr.UnloadPackage("p1").Succeeded);
        Assert.Equal(new[] { "workspace" }, mgr.EnabledToolPackages);
        ToolBindingService.Rebind(mgr.EnabledToolPackages, warnings);
        Assert.Null(FrameworkToolRegistry.Get("my-tools_Echo"));   // 动态业务工具移除
        Assert.NotNull(FrameworkToolRegistry.Get("workspace_GetCurrentTime")); // 仍在启用
        Assert.NotNull(FrameworkToolRegistry.Get("delegation_SubmitDelegation")); // 机制必需保留

        // 已创建 agent 快照隔离：旧工具池不变（仍无 my-tools_Echo，basis 旧实例仍在）
        Assert.DoesNotContain(agent.ToolRegistry.GetAll(), t => t.Name == "my-tools_Echo");
        Assert.Contains(agent.ToolRegistry.GetAll(), t => t.Name == "workspace_GetCurrentTime");
    }
}

