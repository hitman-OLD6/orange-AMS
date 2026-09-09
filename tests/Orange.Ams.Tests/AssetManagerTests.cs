using System.Text.Json;
using System.Text.Json.Nodes;

using Orange.Ams.Assets;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 资产管理器测试（part2-asset-manager 阶段 9）。
/// 内存初始化路径：临时目录构造版本/资产包（不落盘到真实工作区、不重启）。
/// 覆盖：AssetVersion 解析比对、三级校验、分层加载顺序、严格/非严格版本号校对、
/// 资产包注册表顺序 + 后加载覆盖、热插拔 LoadPackage/UnloadPackage。
/// </summary>
[Collection("ams-tests")]
public class AssetManagerTests : IDisposable
{
    private readonly string _root;

    public AssetManagerTests(TestTempDirFixture fixture)
    {
        _root = fixture.CreateTempDir("ams-asset");
    }

    public void Dispose()
    {
        // 重置注册表为纯内置（避免测试间污染）
        BuiltInDefinitions.RegisterAll();
    }

    // ═══════════════ 工具方法 ═══════════════

    private string CreateAsset(string kind, string id, string version,
        string? entryRoles = null, string[]? roles = null, string[]? reports = null, string[]? delegations = null)
    {
        var kindDir = kind == "version" ? "versions" : "packages";
        var dir = Path.Combine(_root, ".ams", kindDir, id);
        Directory.CreateDirectory(dir);
        var manifest = new AssetManifest
        {
            Id = id,
            Kind = kind,
            Version = version,
            EntryRoles = entryRoles?.Split(',').ToList(),
            Roles = roles?.ToList() ?? new(),
            Reports = reports?.ToList() ?? new(),
            Delegations = delegations?.ToList() ?? new(),
        };
        WriteJson(Path.Combine(dir, "manifest.json"), manifest);
        return dir;
    }

    private static void WriteJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(value, DefinitionsJsonOptions.Options));
    }

    private static void WriteRaw(string path, string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
    }

    private static AssetManager Init(string root, bool strict = false)
    {
        var mgr = new AssetManager();
        mgr.Initialize(new AssetManagerOptions
        {
            WorkspaceRoot = root,
            StrictAssetMode = strict,
            AssetRegistryPath = ".ams/asset-registry.json",
        });
        return mgr;
    }

    // ═══════════════ AssetVersion ═══════════════

    [Fact]
    public void AssetVersion_ParseAndCompare()
    {
        var v = AssetVersion.Parse("1.0");
        Assert.Equal(1, v.Major);
        Assert.Equal(0, v.Minor);
        Assert.Equal("1.0", v.ToString());
        Assert.True(v.IsFrameworkCompatible());
        Assert.True(v.SameRelease(new AssetVersion(1, 0)));
        Assert.False(v.SameRelease(new AssetVersion(1, 1)));
        Assert.True(v.SameMajor(new AssetVersion(1, 5)));
        Assert.False(v.SameMajor(new AssetVersion(2, 0)));
        Assert.False(AssetVersion.TryParse("abc", out _));
        Assert.False(AssetVersion.TryParse("1", out _));
        Assert.False(AssetVersion.TryParse("1.0.1", out _));
        Assert.True(AssetVersion.TryParse("1.2", out var parsed));
        Assert.Equal((1, 2), (parsed.Major, parsed.Minor));
        Assert.Throws<FormatException>(() => AssetVersion.Parse("bad"));
    }

    // ═══════════════ 三级校验 ═══════════════

    [Fact]
    public void Warning_MissingDelegationInWhitelist_IsRemoved()
    {
        var dir = CreateAsset("version", "v1", "1.0", roles: new[] { "ProbeRole" });
        WriteJson(Path.Combine(dir, "roles", "ProbeRole.json"), new RoleDefinition
        {
            RoleId = "ProbeRole",
            Name = "探针",
            AllowedDelegationTypes = new() { "GhostDelegation" },
        });

        var mgr = Init(_root);

        Assert.True(mgr.ActiveVersionId == "v1");
        var role = RoleDefinitionRegistry.Get("ProbeRole")!;
        Assert.DoesNotContain("GhostDelegation", role.AllowedDelegationTypes);
    }

    [Fact]
    public void Error_MissingBoundRole_DisablesDelegation()
    {
        var dir = CreateAsset("version", "v1", "1.0", delegations: new[] { "BrokenDel" });
        WriteJson(Path.Combine(dir, "delegations", "BrokenDel.json"), new DelegationDefinition
        {
            TypeId = "BrokenDel",
            Name = "坏委托",
            BackendDefinitionId = "SubAgentBackend",
            BackendConfigJson = new JsonObject { ["boundRoleId"] = "NoSuchRole" },
        });

        var mgr = Init(_root);

        Assert.Null(DelegationTypeRegistry.Get("BrokenDel")); // 禁用：不注册
    }

    [Fact]
    public void Error_MissingReport_DisablesDelegation()
    {
        var dir = CreateAsset("version", "v1", "1.0", delegations: new[] { "BrokenDel" });
        WriteJson(Path.Combine(dir, "delegations", "BrokenDel.json"), new DelegationDefinition
        {
            TypeId = "BrokenDel",
            Name = "坏委托",
            BackendDefinitionId = "SubAgentBackend",
            ReportDefinitionIds = new() { "NoSuchReport" },
        });

        Init(_root);

        Assert.Null(DelegationTypeRegistry.Get("BrokenDel"));
    }

    [Fact]
    public void Fatal_CorruptDefinitionJson_AbortsAsset()
    {
        var dir = CreateAsset("version", "v1", "1.0", roles: new[] { "GoodRole", "BadRole" });
        WriteJson(Path.Combine(dir, "roles", "GoodRole.json"), new RoleDefinition { RoleId = "GoodRole", Name = "好" });
        WriteRaw(Path.Combine(dir, "roles", "BadRole.json"), "{ not valid json !!!");

        var mgr = Init(_root);

        // 损坏定义 → Fatal → 中断该资产加载（GoodRole 也不应注册——同资产装载失败）
        Assert.Null(RoleDefinitionRegistry.Get("GoodRole"));
    }

    [Fact]
    public void NoVersions_SetsNeedsVersionGeneration()
    {
        var mgr = Init(_root);
        Assert.True(mgr.NeedsVersionGeneration);
        Assert.Null(mgr.ActiveVersionId);
    }

    // ═══════════════ 分层加载 ═══════════════

    [Fact]
    public void LoadOrder_RoleReportDelegation_AllLoaded()
    {
        var dir = CreateAsset("version", "v1", "1.0",
            entryRoles: "MyRole",
            roles: new[] { "MyRole" },
            reports: new[] { "MyReport" },
            delegations: new[] { "MyDel" });
        WriteJson(Path.Combine(dir, "roles", "MyRole.json"), new RoleDefinition
        {
            RoleId = "MyRole", Name = "入口", IsEntryRole = true,
            AllowedDelegationTypes = new() { "MyDel" },
        });
        WriteJson(Path.Combine(dir, "reports", "MyReport.json"), new ReportDefinition { TypeId = "MyReport", Name = "汇报" });
        WriteJson(Path.Combine(dir, "delegations", "MyDel.json"), new DelegationDefinition
        {
            TypeId = "MyDel", Name = "委托",
            BackendDefinitionId = "SubAgentBackend",
            BackendConfigJson = new JsonObject { ["boundRoleId"] = "MyRole" },
            ReportDefinitionIds = new() { "MyReport" },
        });

        var mgr = Init(_root);

        Assert.NotNull(RoleDefinitionRegistry.Get("MyRole"));
        Assert.NotNull(ReportDefinitionRegistry.Get("MyReport"));
        Assert.NotNull(DelegationTypeRegistry.Get("MyDel"));
        // EntryRoles 优先 manifest.EntryRoles
        Assert.Single(mgr.EntryRoles);
        Assert.Equal("MyRole", mgr.EntryRoles[0].RoleId);
    }

    [Fact]
    public void EntryRoles_Fallback_ToIsEntryRoleFlag()
    {
        var dir = CreateAsset("version", "v1", "1.0", roles: new[] { "A", "B" });
        WriteJson(Path.Combine(dir, "roles", "A.json"), new RoleDefinition { RoleId = "A", Name = "A" });
        WriteJson(Path.Combine(dir, "roles", "B.json"), new RoleDefinition { RoleId = "B", Name = "B", IsEntryRole = true });

        var mgr = Init(_root);

        Assert.Single(mgr.EntryRoles);
        Assert.Equal("B", mgr.EntryRoles[0].RoleId);
    }

    // ═══════════════ 版本号校对 ═══════════════

    [Fact]
    public void StrictMode_VersionChange_NeedsRestart()
    {
        var dir = CreateAsset("version", "v1", "1.0");
        var mgr = Init(_root, strict: true);

        // 修改版本 1.0 → 1.1 后重载
        var manifestPath = Path.Combine(dir, "manifest.json");
        var manifest = JsonSerializer.Deserialize<AssetManifest>(File.ReadAllText(manifestPath), DefinitionsJsonOptions.Options)!;
        manifest.Version = "1.1";
        WriteJson(manifestPath, manifest);

        var result = mgr.Reload();

        Assert.True(result.NeedsRestart);
        Assert.True(mgr.NeedsRestart);
        // 激活版本冲突 → 版本不加载
        Assert.Null(mgr.ActiveVersionId);
    }

    [Fact]
    public void NonStrictMode_MajorSame_Merges()
    {
        var dir = CreateAsset("version", "v1", "1.0", roles: new[] { "R" });
        WriteJson(Path.Combine(dir, "roles", "R.json"), new RoleDefinition { RoleId = "R", Name = "R" });
        var mgr = Init(_root, strict: false);

        var manifestPath = Path.Combine(dir, "manifest.json");
        var manifest = JsonSerializer.Deserialize<AssetManifest>(File.ReadAllText(manifestPath), DefinitionsJsonOptions.Options)!;
        manifest.Version = "1.1";
        WriteJson(manifestPath, manifest);

        var result = mgr.Reload();

        Assert.False(result.NeedsRestart);
        Assert.Equal("v1", mgr.ActiveVersionId);
        Assert.NotNull(RoleDefinitionRegistry.Get("R"));
    }

    [Fact]
    public void NonStrictMode_MajorChanged_NeedsRestart()
    {
        var dir = CreateAsset("version", "v1", "1.0");
        var mgr = Init(_root, strict: false);

        var manifestPath = Path.Combine(dir, "manifest.json");
        var manifest = JsonSerializer.Deserialize<AssetManifest>(File.ReadAllText(manifestPath), DefinitionsJsonOptions.Options)!;
        manifest.Version = "2.0";
        WriteJson(manifestPath, manifest);

        var result = mgr.Reload();

        Assert.True(result.NeedsRestart);
    }

    [Fact]
    public void FirstLoad_IncompatibleMajor_NeedsRestart()
    {
        CreateAsset("version", "v1", "2.0"); // Major 2 != AssetFramework.Version
        var mgr = Init(_root);
        Assert.True(mgr.NeedsRestart);
    }

    // ═══════════════ 资产包注册表 ═══════════════

    [Fact]
    public void PackageOrder_LaterOverrides()
    {
        // 两个资产包都定义 SharedRole，注册表顺序 p1,p2 → p2 覆盖
        var p1 = CreateAsset("package", "p1", "1.0", roles: new[] { "SharedRole" });
        WriteJson(Path.Combine(p1, "roles", "SharedRole.json"), new RoleDefinition { RoleId = "SharedRole", Name = "P1 版" });
        var p2 = CreateAsset("package", "p2", "1.0", roles: new[] { "SharedRole" });
        WriteJson(Path.Combine(p2, "roles", "SharedRole.json"), new RoleDefinition { RoleId = "SharedRole", Name = "P2 版" });

        var registry = new AssetRegistryFile { Packages = new() { "p1", "p2" } };
        registry.Save(Path.Combine(_root, ".ams", "asset-registry.json"));

        CreateAsset("version", "v1", "1.0");
        var mgr = Init(_root);

        Assert.Equal("P2 版", RoleDefinitionRegistry.Get("SharedRole")!.Name);
    }

    [Fact]
    public void HotPlug_LoadAndUnloadPackage()
    {
        var dir = CreateAsset("package", "p1", "1.0", roles: new[] { "PkgRole" });
        WriteJson(Path.Combine(dir, "roles", "PkgRole.json"), new RoleDefinition { RoleId = "PkgRole", Name = "包角色" });
        CreateAsset("version", "v1", "1.0");

        var mgr = Init(_root);
        Assert.Null(RoleDefinitionRegistry.Get("PkgRole")); // 未在注册表 → 不加载

        var load = mgr.LoadPackage("p1");
        Assert.True(load.Succeeded);
        Assert.NotNull(RoleDefinitionRegistry.Get("PkgRole"));

        var unload = mgr.UnloadPackage("p1");
        Assert.True(unload.Succeeded);
        Assert.Null(RoleDefinitionRegistry.Get("PkgRole")); // 卸载后从运行时注册表移除
    }

    [Fact]
    public void LoadPackage_MissingDir_Fails()
    {
        CreateAsset("version", "v1", "1.0");
        var mgr = Init(_root);
        var result = mgr.LoadPackage("not-exist");
        Assert.False(result.Succeeded);
        Assert.Contains(result.Issues, i => i.Level == AssetIssueLevel.Error);
    }
}
