using System.Text.Json;
using System.Text.Json.Nodes;

using Orange.Ams.AiService;
using Orange.Ams.Assets;
using Orange.Ams.Serialization;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 提示词片段管理器测试（part4-prompt-fragments 阶段 6）。
/// 覆盖：片段文件读写往返、GetText 加载/缓存/清空、缺失兜底（内置版本嵌入式资源）、
/// 版本号校对（X.Y 相同保留 / 不同失效）、草稿/定稿（Z 递增 + 旧版本保留 + 草稿优先）、
/// 反思状态注入（RoleModule.Build 开关切换）、AssetManager 集成（片段填充 / 缺失回退内联）。
/// </summary>
[Collection("ams-tests")]
public class PromptFragmentManagerTests
{
    private readonly TestTempDirFixture _fixture;
    private static readonly JsonSerializerOptions JsonOpts = DefinitionsJsonOptions.Options;

    public PromptFragmentManagerTests(TestTempDirFixture fixture)
    {
        _fixture = fixture;
    }

    // ═══════════════ 片段文件读写往返 ═══════════════

    [Fact]
    public void FragmentFile_读写往返_metadata和版本链保留()
    {
        var file = new PromptFragmentFile
        {
            Id = "TestRole",
            Name = "测试片段",
            Versions =
            {
                new FragmentVersion { Version = "1.0.1", Content = "v1" },
                new FragmentVersion { Version = "1.0.2", Content = "v2" },
            },
        };
        var json = JsonSerializer.Serialize(file, JsonOpts);
        var restored = JsonSerializer.Deserialize<PromptFragmentFile>(json, JsonOpts)!;
        Assert.Equal("TestRole", restored.Id);
        Assert.Equal("测试片段", restored.Name);
        Assert.Equal(2, restored.Versions.Count);
        Assert.Equal("1.0.1", restored.Versions[0].Version);
        Assert.Equal("v2", restored.Versions[1].Content);
    }

    [Fact]
    public void FragmentVersionNumber_解析与递增()
    {
        Assert.True(FragmentVersionNumber.TryParse("1.0.1", out var v));
        Assert.Equal(new FragmentVersionNumber(1, 0, 1), v);
        Assert.Equal("1.0.2", v.IncrementPatch().ToString());
        Assert.False(FragmentVersionNumber.TryParse("1.0", out _));
        Assert.False(FragmentVersionNumber.TryParse("a.b.c", out _));
    }

    // ═══════════════ GetText 加载 / 缓存 / 清空 ═══════════════

    [Fact]
    public void GetText_首次加载_缓存命中_显式清空后重载最新()
    {
        var root = NewRoot();
        try
        {
            var promptsDir = PrepareManager(root, "TestRole", "v1-content");

            // 首次加载
            Assert.Equal("v1-content", PromptFragmentManager.Instance.GetText("TestRole"));

            // 缓存命中：文件已修改但 GetText 仍返回缓存值
            WriteFragment(promptsDir, "TestRole", "v2-content");
            Assert.Equal("v1-content", PromptFragmentManager.Instance.GetText("TestRole"));

            // 显式清空 → 下次加载最新版
            PromptFragmentManager.Instance.ClearCache();
            Assert.Equal("v2-content", PromptFragmentManager.Instance.GetText("TestRole"));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void GetText_未注册无兜底_返回null()
    {
        var root = NewRoot();
        try
        {
            PrepareEmptyManager(root);
            Assert.Null(PromptFragmentManager.Instance.GetText("NoSuchFragment"));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    // ═══════════════ 缺失兜底（内置版本嵌入式资源）═══

    [Fact]
    public void GetText_片段缺失_回退内置版本兜底片段()
    {
        var root = NewRoot();
        try
        {
            // 未注册任何来源：内置版本 1.0 的 prompts/AdapterRole.json（嵌入式资源）作兜底
            PrepareEmptyManager(root);
            var text = PromptFragmentManager.Instance.GetText("AdapterRole");
            Assert.NotNull(text);
            Assert.Contains("前台助手", text);
            // 兜底不可编辑（GetInfo）
            var info = PromptFragmentManager.Instance.GetInfo("AdapterRole");
            Assert.NotNull(info);
            Assert.False(info.Editable);
            Assert.Null(info.FilePath);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    // ═══════════════ 版本号校对（R1g）═══════════════

    [Fact]
    public void OnAssetsReloaded_X相同保留缓存_X不同失效()
    {
        var root = NewRoot();
        try
        {
            var promptsDir = PrepareManager(root, "TestRole", "v1-content");
            Assert.Equal("v1-content", PromptFragmentManager.Instance.GetText("TestRole")); // 建立缓存

            // X.Y 相同（严格模式）→ 缓存保留
            PromptFragmentManager.Instance.OnAssetsReloaded(true, new[] { AssetVersion.Parse("1.0") });
            WriteFragment(promptsDir, "TestRole", "changed-content");
            Assert.Equal("v1-content", PromptFragmentManager.Instance.GetText("TestRole"));

            // X.Y 不同（严格模式）→ 缓存失效，重载最新
            PromptFragmentManager.Instance.OnAssetsReloaded(true, new[] { AssetVersion.Parse("1.1") });
            Assert.Equal("changed-content", PromptFragmentManager.Instance.GetText("TestRole"));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void OnAssetsReloaded_非严格模式_X相同即保留()
    {
        var root = NewRoot();
        try
        {
            var promptsDir = PrepareManager(root, "TestRole", "v1-content");
            Assert.Equal("v1-content", PromptFragmentManager.Instance.GetText("TestRole")); // 建立缓存

            // 非严格：仅 Y 不同（X 相同）→ 保留缓存
            PromptFragmentManager.Instance.OnAssetsReloaded(false, new[] { AssetVersion.Parse("1.5") });
            WriteFragment(promptsDir, "TestRole", "changed-content");
            Assert.Equal("v1-content", PromptFragmentManager.Instance.GetText("TestRole"));

            // X 不同 → 失效
            PromptFragmentManager.Instance.OnAssetsReloaded(false, new[] { AssetVersion.Parse("2.0") });
            Assert.Equal("changed-content", PromptFragmentManager.Instance.GetText("TestRole"));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    // ═══════════════ 写回 / 草稿 / 定稿（R8）═══════════════

    [Fact]
    public void WriteDraft_CommitDraft_草稿优先_Z递增_旧版本保留()
    {
        var root = NewRoot();
        try
        {
            var promptsDir = PrepareManager(root, "TestRole", "v1-content");

            // 草稿写入 → GetText 草稿优先返回（P13 裁决子问题）
            PromptFragmentManager.Instance.WriteDraft("TestRole", "draft-1");
            Assert.Equal("draft-1", PromptFragmentManager.Instance.GetText("TestRole"));

            // 定稿 → Z 递增（1.0.1 → 1.0.2），旧版本保留
            Assert.True(PromptFragmentManager.Instance.CommitDraft("TestRole"));
            var file = LoadFragment(promptsDir, "TestRole");
            Assert.Equal(2, file.Versions.Count);
            Assert.Equal("1.0.1", file.Versions[0].Version);
            Assert.Equal("1.0.2", file.Versions[1].Version);
            Assert.Equal("draft-1", file.Versions[1].Content);
            Assert.Equal("draft-1", PromptFragmentManager.Instance.GetText("TestRole"));

            // 再次定稿 → 1.0.3；无草稿定稿返回 false
            PromptFragmentManager.Instance.WriteDraft("TestRole", "draft-2");
            Assert.True(PromptFragmentManager.Instance.CommitDraft("TestRole"));
            Assert.False(PromptFragmentManager.Instance.CommitDraft("TestRole"));
            Assert.Equal("draft-2", PromptFragmentManager.Instance.GetText("TestRole"));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void WriteDraft_内置兜底片段_不可编辑()
    {
        var root = NewRoot();
        try
        {
            PrepareEmptyManager(root);
            Assert.NotNull(PromptFragmentManager.Instance.GetText("AdapterRole")); // 兜底存在

            PromptFragmentManager.Instance.WriteDraft("AdapterRole", "should-not-apply");
            Assert.NotEqual("should-not-apply", PromptFragmentManager.Instance.GetText("AdapterRole"));
            Assert.False(PromptFragmentManager.Instance.CommitDraft("AdapterRole"));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    // ═══════════════ GetInfo 元数据（R9）═══════════════

    [Fact]
    public void GetInfo_返回ID版本路径可修改性()
    {
        var root = NewRoot();
        try
        {
            var promptsDir = PrepareManager(root, "TestRole", "v1-content");
            var info = PromptFragmentManager.Instance.GetInfo("TestRole");
            Assert.NotNull(info);
            Assert.Equal("TestRole", info.Id);
            Assert.Equal("1.0.1", info.Version);
            Assert.True(info.Editable);
            Assert.NotNull(info.FilePath);
            Assert.Equal(Path.Combine(promptsDir, "TestRole.json"), info.FilePath);
            Assert.Equal(promptsDir, PromptFragmentManager.Instance.GetFilePath("TestRole") is { } p ? Path.GetDirectoryName(p) : null);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    // ═══════════════ AssetManager 集成 ═══════════════

    [Fact]
    public void AssetManager_角色PromptText从片段填充()
    {
        var root = NewRoot();
        try
        {
            WriteTestVersion(root, "v1", writeFragment: true);
            var mgr = new AssetManager();
            mgr.Initialize(new AssetManagerOptions { WorkspaceRoot = root, AssetRegistryPath = ".ams/asset-registry.json" });

            var role = RoleDefinitionRegistry.Get("TestRole");
            Assert.NotNull(role);
            Assert.Equal("fragment-content", role.PromptText); // 片段优先
            Assert.Equal("TestRole", role.PromptFragmentId);
        }
        finally
        {
            DeleteRoot(root);
            BuiltInDefinitions.RegisterAll();
        }
    }

    [Fact]
    public void AssetManager_片段缺失_回退内联PromptText()
    {
        var root = NewRoot();
        try
        {
            WriteTestVersion(root, "v1", writeFragment: false);
            var mgr = new AssetManager();
            mgr.Initialize(new AssetManagerOptions { WorkspaceRoot = root, AssetRegistryPath = ".ams/asset-registry.json" });

            var role = RoleDefinitionRegistry.Get("TestRole");
            Assert.NotNull(role);
            Assert.Equal("inline-content", role.PromptText); // 缺失回退内联
        }
        finally
        {
            DeleteRoot(root);
            BuiltInDefinitions.RegisterAll();
        }
    }

    // ═══════════════ 反思状态注入（R9）═══════════════

    [Fact]
    public void RoleModule_Build_反思状态开启_注入元数据包装()
    {
        var root = NewRoot();
        try
        {
            var promptsDir = PrepareManager(root, "TestRole", "hello");
            var role = BuildReflectionRole(reflectionMode: true);
            var module = RoleModule.CreateFrom(role);
            var agent = BuildAgent(module);

            var container = module.Build(new ContextOperationContainer(), new BuildContext());
            var text = ExtractFirstFragment(container);

            Assert.Contains("<prompt-fragment id=\"TestRole\"", text);
            Assert.Contains("version=\"1.0.1\"", text);
            Assert.Contains("editable=\"true\"", text);
            Assert.Contains("</prompt-fragment>", text);
            Assert.Contains(promptsDir, text); // path 元数据
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void RoleModule_Build_非反思状态_与现有一致()
    {
        var root = NewRoot();
        try
        {
            PrepareManager(root, "TestRole", "hello");
            var role = BuildReflectionRole(reflectionMode: false);
            var module = RoleModule.CreateFrom(role);
            var agent = BuildAgent(module);

            var container = module.Build(new ContextOperationContainer(), new BuildContext());
            var text = ExtractFirstFragment(container);

            Assert.Equal("hello", text); // 原样注入，无元数据包装
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    // ═══════════════ 辅助 ═══════════════

    private string NewRoot()
        => _fixture.CreateTempDir("ams-frag");

    private static void DeleteRoot(string root)
    {
        // 临时目录由 TestTempDirFixture 集合结束统一清理
    }

    /// <summary>配置管理器（临时目录）+ 注册 TestRole 来源 + 写片段文件，返回 prompts 目录。</summary>
    private static string PrepareManager(string root, string fragmentId, string content)
    {
        var promptsDir = Path.Combine(root, "prompts");
        PromptFragmentManager.Instance.Configure(root, "builtin-1.0");
        PromptFragmentManager.Instance.RegisterAssetPrompts("v1", promptsDir, AssetVersion.Parse("1.0"), new[] { fragmentId });
        WriteFragment(promptsDir, fragmentId, content);
        return promptsDir;
    }

    /// <summary>配置管理器（临时目录）但不注册任何来源。</summary>
    private static void PrepareEmptyManager(string root)
    {
        PromptFragmentManager.Instance.Configure(root, "builtin-1.0");
        PromptFragmentManager.Instance.ClearSources();
        PromptFragmentManager.Instance.ClearCache();
    }

    private static void WriteFragment(string promptsDir, string fragmentId, string content)
    {
        Directory.CreateDirectory(promptsDir);
        var file = new PromptFragmentFile
        {
            Id = fragmentId,
            Name = "测试片段",
            Versions = { new FragmentVersion { Version = "1.0.1", Content = content } },
        };
        File.WriteAllText(Path.Combine(promptsDir, fragmentId + ".json"), JsonSerializer.Serialize(file, JsonOpts));
    }

    private static PromptFragmentFile LoadFragment(string promptsDir, string fragmentId)
        => JsonSerializer.Deserialize<PromptFragmentFile>(File.ReadAllText(Path.Combine(promptsDir, fragmentId + ".json")), JsonOpts)!;

    /// <summary>写最小测试版本目录（manifest + roles/TestRole.json + 可选 prompts/TestRole.json）。</summary>
    private static void WriteTestVersion(string root, string versionId, bool writeFragment)
    {
        var versionDir = Path.Combine(root, ".ams", "versions", versionId);
        var rolesDir = Path.Combine(versionDir, "roles");
        Directory.CreateDirectory(rolesDir);
        var manifest = new AssetManifest
        {
            Id = versionId,
            Kind = "version",
            Version = "1.0",
            Roles = { "TestRole" },
            Prompts = { "TestRole" },
        };
        File.WriteAllText(Path.Combine(versionDir, "manifest.json"), JsonSerializer.Serialize(manifest, JsonOpts));
        var role = new RoleDefinition
        {
            RoleId = "TestRole",
            Name = "测试角色",
            PromptText = "inline-content",
            PromptFragmentId = "TestRole",
        };
        File.WriteAllText(Path.Combine(rolesDir, "TestRole.json"), JsonSerializer.Serialize(role, JsonOpts));
        if (writeFragment)
            WriteFragment(Path.Combine(versionDir, "prompts"), "TestRole", "fragment-content");
    }

    /// <summary>构造带 PromptFragmentId + 可选 reflectionMode 配置的测试 Role。</summary>
    private static RoleDefinition BuildReflectionRole(bool reflectionMode)
    {
        var role = new RoleDefinition
        {
            RoleId = "TestRole",
            Name = "测试角色",
            PromptText = "hello",
            PromptFragmentId = "TestRole",
        };
        if (reflectionMode)
        {
            var cfg = new TestConfigBase("ConfigModule");
            cfg.SetValue("reflectionMode", true);
            role.RoleConfigs = new Dictionary<string, JsonObject> { ["ConfigModule"] = cfg.Serialize() };
        }
        return role;
    }

    private static Agent BuildAgent(RoleModule roleModule)
    {
        var options = new AgentOptions(
            new ConfigModule(),
            roleModule,
            new InstructionModule(),
            new ContextManagerModule(),
            new ConversationModule(),
            new AiServiceModule(new AiServiceManager()),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),
            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule());
        return AgentBuilder.Create(options);
    }

    private static string ExtractFirstFragment(ContextOperationContainer container)
    {
        var inject = Assert.Single(container.Operations.OfType<InjectOperation>());
        return inject.Entry.ToMessages()[0].Fragments[0].Content;
    }
}
