using System.Text.Json;

using Orange.Ams;
using Orange.Ams.Assets;
using Orange.Ams.Definitions;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 内置版本迁移测试（part3-builtin-version 阶段 6）。
/// 覆盖：嵌入资源完整性、定义等价（生成 JSON 反序列化 == BuiltInDefinitions）、
/// jsonSchema 渲染等价（PocoJsonSchemaBuilder 输出 == RenderFromPoco）、
/// BuiltinVersionProvider 生成/幂等、EngineToolCatalog、ToolBindingService、
/// AssetManager.EnabledToolPackages 收集。
/// </summary>
[Collection("ams-tests")]
public class BuiltinVersionTests
{
    private readonly TestTempDirFixture _fixture;

    public BuiltinVersionTests(TestTempDirFixture fixture)
    {
        _fixture = fixture;
    }

    private const string ManifestRel = "1.0/manifest.json";

    // ═══════════════ 嵌入资源完整性 ═══════════════

    [Fact]
    public void EmbeddedResources_ManifestAndDefinitionsComplete()
    {
        var assembly = typeof(BuiltinVersionProvider).Assembly;
        var resolved = assembly.GetManifestResourceNames()
            .Where(n => BuiltinVersionProvider.TryResolveBuiltinPath(n, out _))
            .ToList();
        Assert.NotEmpty(resolved);

        var manifest = LoadBuiltin<AssetManifest>(ManifestRel)!;
        Assert.Equal("version", manifest.Kind);
        Assert.Equal("1.0", manifest.Version);
        // ADR 0041：basis/ams 大包拆分为细粒度包（manifest 声明全部启用；机制必需包 delegation/internal-delegation 不随版本）
        // ADR 0042：阅读工具二次拆包——file-read（直接阅读）与 file-window（窗口化）均在 manifest
        Assert.Contains("file-read", manifest.Tools);
        Assert.Contains("file-window", manifest.Tools);
        Assert.Contains("grill", manifest.Tools);
        Assert.DoesNotContain("basis", manifest.Tools);
        Assert.DoesNotContain("ams", manifest.Tools);
        Assert.DoesNotContain("delegation", manifest.Tools);
        Assert.DoesNotContain("internal-delegation", manifest.Tools);
        Assert.Equal(new[] { "AdapterRole", "PlannerPlanningRole", "TestPlannerAnalysisRole", "LppDailyRole", "CodeFacetManagerRole" }, manifest.EntryRoles);
        Assert.Equal(BuiltInDefinitions.GetAllRoles().Count, manifest.Roles.Count);
        Assert.Equal(BuiltInDefinitions.GetAllDelegations().Count, manifest.Delegations.Count);
        // 每个声明 ID 均有定义 JSON
        foreach (var id in manifest.Roles)
            Assert.NotNull(LoadBuiltin<RoleDefinition>($"1.0/roles/{id}.json"));
        foreach (var id in manifest.Delegations)
            Assert.NotNull(LoadBuiltin<DelegationDefinition>($"1.0/delegations/{id}.json"));
        foreach (var id in manifest.Reports)
            Assert.NotNull(LoadBuiltin<ReportDefinition>($"1.0/reports/{id}.json"));
    }

    [Fact]
    public void EmbeddedResources_ExcludesCommonReports()
    {
        var manifest = LoadBuiltin<AssetManifest>(ManifestRel)!;
        foreach (var common in ReportDefinitionRegistry.CommonReportTypeIds)
            Assert.DoesNotContain(common, manifest.Reports);
        // 通用汇报留引擎（BuiltInDefinitions 仍含）
        Assert.Contains("Success", BuiltInDefinitions.GetAllReports().Select(r => r.TypeId));
    }

    // ═══════════════ 定义等价 ═══════════════

    [Fact]
    public void GeneratedRoles_EquivalentToBuiltInDefinitions()
    {
        var manifest = LoadBuiltin<AssetManifest>(ManifestRel)!;
        var builtins = BuiltInDefinitions.GetAllRoles().ToDictionary(r => r.RoleId);
        Assert.Equal(builtins.Count, manifest.Roles.Count);
        foreach (var id in manifest.Roles)
        {
            var generated = LoadBuiltin<RoleDefinition>($"1.0/roles/{id}.json")!;
            var builtin = builtins[id];
            Assert.Equal(builtin.RoleId, generated.RoleId);
            Assert.Equal(builtin.Name, generated.Name);
            Assert.Equal(builtin.PromptText, generated.PromptText);
            Assert.Equal(builtin.AllowedDelegationTypes, generated.AllowedDelegationTypes);
            Assert.Equal(builtin.AllowedToolNames, generated.AllowedToolNames);
            Assert.Equal(builtin.AllowedTags, generated.AllowedTags);
            Assert.Equal(builtin.RequiredModalities, generated.RequiredModalities);
            Assert.Equal(builtin.AdvanceTargetRoleId, generated.AdvanceTargetRoleId);
            Assert.Equal(builtin.Keyword, generated.Keyword);
            Assert.Equal(builtin.CachePreferring, generated.CachePreferring);
            Assert.Equal(JsonSerializer.Serialize(builtin.RoleConfigs), JsonSerializer.Serialize(generated.RoleConfigs));
            Assert.Equal(JsonSerializer.Serialize(builtin.PhaseConfig), JsonSerializer.Serialize(generated.PhaseConfig));
        }
    }

    [Fact]
    public void GeneratedDelegations_EquivalentToBuiltInDefinitions()
    {
        var manifest = LoadBuiltin<AssetManifest>(ManifestRel)!;
        var builtins = BuiltInDefinitions.GetAllDelegations().ToDictionary(d => d.TypeId);
        Assert.Equal(builtins.Count, manifest.Delegations.Count);
        foreach (var id in manifest.Delegations)
        {
            var generated = LoadBuiltin<DelegationDefinition>($"1.0/delegations/{id}.json")!;
            var builtin = builtins[id];
            Assert.Equal(builtin.TypeId, generated.TypeId);
            Assert.Equal(builtin.Name, generated.Name);
            Assert.Equal(builtin.Description, generated.Description);
            Assert.Equal(builtin.DelegationCategory, generated.DelegationCategory);
            Assert.Equal(builtin.ReportDefinitionIds, generated.ReportDefinitionIds);
            Assert.Equal(builtin.BackendDefinitionId, generated.BackendDefinitionId);
            Assert.Equal(builtin.WorkflowPrompt, generated.WorkflowPrompt);
            Assert.Equal(JsonSerializer.Serialize(builtin.BackendConfigJson), JsonSerializer.Serialize(generated.BackendConfigJson));
            // FormType 有值 → 生成的 jsonSchema 非空
            if (builtin.FormType is not null)
                Assert.NotNull(generated.JsonSchema);
        }
    }

    [Fact]
    public void GeneratedReports_EquivalentToBuiltInDefinitions()
    {
        var manifest = LoadBuiltin<AssetManifest>(ManifestRel)!;
        var builtins = BuiltInDefinitions.GetAllReports().ToDictionary(r => r.TypeId);
        foreach (var id in manifest.Reports)
        {
            var generated = LoadBuiltin<ReportDefinition>($"1.0/reports/{id}.json")!;
            var builtin = builtins[id];
            Assert.Equal(builtin.TypeId, generated.TypeId);
            Assert.Equal(builtin.Name, generated.Name);
            Assert.Equal(builtin.Description, generated.Description);
            if (builtin.FormType is not null)
                Assert.NotNull(generated.JsonSchema);
        }
    }

    // ═══════════════ jsonSchema 渲染等价 ═══════════════

    [Fact]
    public void Render_GeneratedJsonSchema_MatchesPocoRender()
    {
        // 有 FormType 的委托：RenderFromJsonSchema(生成的 jsonSchema) == RenderFromPoco(FormType)
        foreach (var builtin in BuiltInDefinitions.GetAllDelegations())
        {
            if (builtin.FormType is null)
                continue;
            var generated = LoadBuiltin<DelegationDefinition>($"1.0/delegations/{builtin.TypeId}.json")!;
            var fromSchema = SchemaNotationRenderer.RenderFromJsonSchema(generated.JsonSchema!.ToJsonString());
            var fromPoco = SchemaNotationRenderer.RenderFromPoco(builtin.FormType);
            Assert.Equal(fromPoco, fromSchema);
        }
        // 有 FormType 的汇报（通用汇报不随版本分发，跳过）
        foreach (var builtin in BuiltInDefinitions.GetAllReports())
        {
            if (builtin.FormType is null || ReportDefinitionRegistry.CommonReportTypeIds.Contains(builtin.TypeId))
                continue;
            var generated = LoadBuiltin<ReportDefinition>($"1.0/reports/{builtin.TypeId}.json")!;
            var fromSchema = SchemaNotationRenderer.RenderFromJsonSchema(generated.JsonSchema!.ToJsonString());
            var fromPoco = SchemaNotationRenderer.RenderFromPoco(builtin.FormType);
            Assert.Equal(fromPoco, fromSchema);
        }
    }

    // ═══════════════ BuiltinVersionProvider ═══════════════

    [Fact]
    public void Generate_WritesVersionToDisk_AndIdempotent()
    {
        var root = _fixture.CreateTempDir("ams-builtin");
        try
        {
            Assert.True(BuiltinVersionProvider.Generate(root));
            Assert.True(BuiltinVersionProvider.IsInstalled(root));

            var manifestPath = Path.Combine(root, ".ams", "versions", BuiltinVersionProvider.BuiltinVersionId, "manifest.json");
            var original = File.ReadAllText(manifestPath);

            // 幂等：已存在不覆盖（保留用户修改）
            File.WriteAllText(manifestPath, original + "\n// user edit");
            Assert.True(BuiltinVersionProvider.Generate(root));
            Assert.EndsWith("// user edit", File.ReadAllText(manifestPath));
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }

    // ═══════════════ EngineToolCatalog ═══════════════

    [Fact]
    public void EngineToolCatalog_ContainsSplitPackages()
    {
        // ADR 0041：basis 拆分为 file-read/file-op 等；ams 拆分为 grill/skill 等
        // ADR 0042：阅读工具二次拆包——file-window（窗口化）与 file-read（直接阅读）均在目录
        Assert.True(EngineToolCatalog.Contains("file-read"));
        Assert.True(EngineToolCatalog.Contains("file-window"));
        Assert.True(EngineToolCatalog.Contains("grill"));
        Assert.False(EngineToolCatalog.Contains("no-such-package"));
        Assert.NotEmpty(EngineToolCatalog.GetClasses("file-read"));
        Assert.NotEmpty(EngineToolCatalog.GetClasses("file-window"));
        Assert.NotEmpty(EngineToolCatalog.GetClasses("grill"));
        Assert.False(EngineToolCatalog.Contains("basis"));
        Assert.False(EngineToolCatalog.Contains("ams"));
        // 机制必需工具不在目录（由引擎无条件注册，不随版本）
        Assert.False(EngineToolCatalog.Contains("delegation"));
        Assert.False(EngineToolCatalog.Contains("internal-delegation"));
        // 机制必需工具不在目录（由引擎无条件注册）
        Assert.DoesNotContain(typeof(DelegationTools), EngineToolCatalog.GetAllClasses());
    }

    [Fact]
    public void EngineToolCatalog_ScanAndCreate_ProducesTools()
    {
        var fileOpTools = EngineToolCatalog.ScanAndCreate("file-op");
        Assert.NotEmpty(fileOpTools);
        Assert.Contains(fileOpTools, t => t.Name == "file-op_WriteFile");
        Assert.All(fileOpTools, t => Assert.StartsWith("file-op_", t.Name));
        // workspace 包含 GetCurrentTime（原 basis_GetCurrentTime）
        Assert.Contains(EngineToolCatalog.ScanAndCreate("workspace"), t => t.Name == "workspace_GetCurrentTime");
    }

    // ═══════════════ ToolBindingService ═══════════════

    [Fact]
    public void ToolBindingService_BindsEnabledPackages_AndWarnsUnknown()
    {
        FrameworkTagRegistry.Clear();
        FrameworkToolRegistry.Clear();
        ToolPackageRegistry.Clear();
        try
        {
            FrameworkTagRegistry.RegisterTags(new[] { "file-op", "file-history" });

            // 预注册 file-op 包层1元数据（模拟 RegisterBusinessToolMetadata）
            var fileOpMetadata = EngineToolCatalog.ScanAndCreate("file-op")
                .Select(f => ToolMetadata.From(f, ToolSourceType.Reflection))
                .ToList();
            ToolPackageRegistry.RegisterPackage("file-op", new[] { "file-op" }, fileOpMetadata);

            var warnings = new List<string>();
            ToolBindingService.BindEnabledPackages(new[] { "file-op", "no-such-package" }, warnings);

            Assert.Contains(warnings, w => w.Contains("no-such-package"));
            Assert.NotNull(FrameworkToolRegistry.Get("file-op_WriteFile"));
            Assert.True(ToolPackageRegistry.IsExecutable("file-op_WriteFile"));
            // 未声明包不绑定执行
            Assert.False(ToolPackageRegistry.IsExecutable("internal-delegation_RequestInternalDelegation"));
        }
        finally
        {
            FrameworkToolRegistry.Clear();
            ToolPackageRegistry.Clear();
            FrameworkTagRegistry.Clear();
            FrameworkTagRegistry.RegisterTags(new[] { "file-op", "file-history" }); // 恢复框架默认（ADR 0041）
        }
    }

    // ═══════════════ AssetManager.EnabledToolPackages ═══════════════

    [Fact]
    public void EnabledToolPackages_CollectedFromManifestAndPackages_Deduplicated()
    {
        var root = _fixture.CreateTempDir("ams-tools");
        try
        {
            var versionDir = Path.Combine(root, ".ams", "versions", "v1");
            WriteManifest(versionDir, new AssetManifest
            {
                Id = "v1", Kind = "version", Version = "1.0",
                Roles = { "AdapterRole" },
                Tools = { "file-op", "delegation" },
            });
            // M-4：激活版本必须可完整加载——manifest 声明的 Role 需有对应定义 JSON，否则 Reload 中断
            WriteJson(Path.Combine(versionDir, "roles", "AdapterRole.json"), new RoleDefinition
            {
                RoleId = "AdapterRole",
                Name = "Adapter Role",
                PromptText = "测试入口角色",
                IsEntryRole = true,
            });
            // 资产包 p1 声明 [delegation, file-op]（乱序 + 重复 → 保序去重）
            var pkgDir = Path.Combine(root, ".ams", "packages", "p1");
            WriteManifest(pkgDir, new AssetManifest
            {
                Id = "p1", Kind = "package", Version = "1.0",
                Tools = { "delegation", "file-op" },
            });
            WriteRegistry(root, new AssetRegistryFile { Packages = { "p1" } });

            var mgr = new AssetManager();
            mgr.Initialize(new AssetManagerOptions { WorkspaceRoot = root, AssetRegistryPath = ".ams/asset-registry.json" });

            Assert.Equal(new[] { "file-op", "delegation" }, mgr.EnabledToolPackages);
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
            BuiltInDefinitions.RegisterAll();
        }
    }

    [Fact]
    public void NoVersions_EnabledToolPackages_Empty()
    {
        var root = _fixture.CreateTempDir("ams-tools-none");
        try
        {
            var mgr = new AssetManager();
            mgr.Initialize(new AssetManagerOptions { WorkspaceRoot = root, AssetRegistryPath = ".ams/asset-registry.json" });
            Assert.True(mgr.NeedsVersionGeneration);
            Assert.Empty(mgr.EnabledToolPackages);
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
            BuiltInDefinitions.RegisterAll();
        }
    }

    // ═══════════════ 辅助 ═══════════════

    private static T? LoadBuiltin<T>(string relativePath) where T : class
    {
        var assembly = typeof(BuiltinVersionProvider).Assembly;
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (BuiltinVersionProvider.TryResolveBuiltinPath(name, out var rel)
                && string.Equals(NormalizePath(rel), NormalizePath(relativePath), StringComparison.OrdinalIgnoreCase))
            {
                using var stream = assembly.GetManifestResourceStream(name)!;
                return JsonSerializer.Deserialize<T>(stream, DefinitionsJsonOptions.Options);
            }
        }
        return null;
    }

    private static string NormalizePath(string path) => path.Replace('\\', '/');

    private static void WriteManifest(string dir, AssetManifest manifest)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "manifest.json"), JsonSerializer.Serialize(manifest, DefinitionsJsonOptions.Options));
    }

    private static void WriteJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(value, DefinitionsJsonOptions.Options));
    }

    private static void WriteRegistry(string root, AssetRegistryFile registry)
    {
        Directory.CreateDirectory(Path.Combine(root, ".ams"));
        registry.Save(Path.Combine(root, ".ams", "asset-registry.json"));
    }
}
