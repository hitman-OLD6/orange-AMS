using System.Text.Json.Nodes;

using Orange.Ams;
using Orange.Ams.AiService;
using Orange.Ams.App;
using Orange.Ams.Config;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 配置系统测试（ADR 0029）——ConfigBase、GlobalConfigManager、ConfigSystem 合并、ConfigModule 改造、TaskConfigModule。
/// </summary>
[Collection("ams-tests")]
public class ConfigBaseTests
{
    private readonly TestTempDirFixture _fixture;

    public ConfigBaseTests(TestTempDirFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public void 黑板字典_GetSet_基本读写()
    {
        var cfg = new TestConfigBase("TestModule");
        cfg.SetValue("key1", "value1");
        cfg.SetValue("key2", 42);

        Assert.Equal("value1", cfg.Get<string>("key1"));
        Assert.Equal(42, cfg.Get<int>("key2"));
    }

    [Fact]
    public void 黑板字典_键不存在_返回默认值()
    {
        var cfg = new TestConfigBase("TestModule");
        Assert.Null(cfg.Get<string>("missing"));
        Assert.Equal(99, cfg.Get("missing", 99));
    }

    [Fact]
    public void Serialize_Deserialize_往返一致()
    {
        var original = new TestConfigBase("TestModule");
        original.SetWorkspaceRoot("/test/path");
        original.SetDefaultToolTimeout(120);

        var json = original.Serialize();

        var restored = new TestConfigBase("TestModule");
        restored.Deserialize(json);

        Assert.Equal("/test/path", restored.Get<string>("workspaceRoot"));
        Assert.Equal(120.0, restored.Get<double>("defaultToolTimeout"));
    }

    [Fact]
    public void ConfigJsonIO_文件读写往返()
    {
        var path = Path.Combine(_fixture.Root, $"config-test-{Guid.NewGuid():N}.json");
        try
        {
            var data = new JsonObject { ["key"] = "value", ["num"] = 42 };
            ConfigJsonIO.SaveFile(path, data);

            var loaded = ConfigJsonIO.LoadFile(path);
            Assert.NotNull(loaded);
            Assert.Equal("value", loaded!["key"]!.GetValue<string>());
            Assert.Equal(42, loaded["num"]!.GetValue<int>());
        }
        finally
        {
            // 临时文件由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public void ConfigJsonIO_文件不存在_返回null()
    {
        var result = ConfigJsonIO.LoadFile(Path.Combine(_fixture.Root, "nonexistent-config.json"));
        Assert.Null(result);
    }

    [Fact]
    public void CreateFromJson_未注册类型_回退基类()
    {
        var data = new JsonObject { ["customField"] = "test" };
        var cfg = ConfigBase.CreateFromJson("UnregisteredModule", data);
        Assert.Equal("UnregisteredModule", cfg.ModuleTypeId);
        Assert.Equal("test", cfg.Get<string>("customField"));
    }

    [Fact]
    public void MergeFrom_非null字段覆盖()
    {
        var base_ = new TestConfigBase("TestModule");
        base_.SetValue("a", "base");
        base_.SetValue("b", "base");

        var overlay = new TestConfigBase("TestModule");
        overlay.SetValue("b", "overlay");
        overlay.SetValue("c", "overlay");

        base_.MergeFrom(overlay);

        Assert.Equal("base", base_.Get<string>("a"));     // 未覆盖
        Assert.Equal("overlay", base_.Get<string>("b"));  // 覆盖
        Assert.Equal("overlay", base_.Get<string>("c"));  // 新增
    }
}

[Collection("ams-tests")]
public class GlobalConfigManagerTests
{
    private readonly TestTempDirFixture _fixture;

    public GlobalConfigManagerTests(TestTempDirFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public void Load_解析多节配置文件()
    {
        var path = Path.Combine(_fixture.Root, $"gcm-test-{Guid.NewGuid():N}.json");
        try
        {
            var data = new JsonObject
            {
                ["ConfigModule"] = new JsonObject { ["workspaceRoot"] = "/test" },
                ["AiServiceModule"] = new JsonObject { ["enableStreaming"] = true },
            };
            ConfigJsonIO.SaveFile(path, data);

            GlobalConfigManager.Load(path);

            Assert.NotNull(GlobalConfigManager.GetSection("ConfigModule"));
            Assert.NotNull(GlobalConfigManager.GetSection("AiServiceModule"));
            Assert.Null(GlobalConfigManager.GetSection("NonExistent"));
        }
        finally
        {
            // 临时文件由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public void GetConfig_填充ConfigBase()
    {
        var path = Path.Combine(_fixture.Root, $"gcm-test-{Guid.NewGuid():N}.json");
        try
        {
            var data = new JsonObject
            {
                ["TestModule"] = new JsonObject { ["field1"] = "value1" },
            };
            ConfigJsonIO.SaveFile(path, data);
            GlobalConfigManager.Load(path);

            var target = new TestConfigBase("TestModule");
            GlobalConfigManager.GetConfig("TestModule", target);

            Assert.Equal("value1", target.Get<string>("field1"));
        }
        finally
        {
            // 临时文件由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public void Reload_刷新配置()
    {
        var path = Path.Combine(_fixture.Root, $"gcm-reload-{Guid.NewGuid():N}.json");
        try
        {
            ConfigJsonIO.SaveFile(path, new JsonObject { ["TestModule"] = new JsonObject { ["v"] = "old" } });
            GlobalConfigManager.Load(path);

            ConfigJsonIO.SaveFile(path, new JsonObject { ["TestModule"] = new JsonObject { ["v"] = "new" } });
            GlobalConfigManager.Reload();

            var section = GlobalConfigManager.GetSection("TestModule");
            Assert.Equal("new", section!["v"]!.GetValue<string>());
        }
        finally
        {
            // 临时文件由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public void GenerateTemplate_生成已注册类型的默认占位文件()
    {
        // 注册一个测试配置类型
        var testModuleTypeId = $"TestGenTemplate-{Guid.NewGuid():N}";
        GlobalConfigManager.RegisterConfigType(testModuleTypeId, () =>
        {
            var cfg = new TestConfigBase(testModuleTypeId);
            cfg.SetValue("defaultField", "default");
            return cfg;
        });

        var path = Path.Combine(_fixture.Root, $"template-{Guid.NewGuid():N}.json");
        try
        {
            GlobalConfigManager.GenerateTemplate(path);

            // 验证文件已生成
            Assert.True(File.Exists(path));

            // 验证文件内容包含已注册类型
            var loaded = ConfigJsonIO.LoadFile(path);
            Assert.NotNull(loaded);
            Assert.True(loaded!.ContainsKey(testModuleTypeId));

            // 验证默认值
            var section = loaded[testModuleTypeId]!.AsObject();
            Assert.Equal("default", section["defaultField"]!.GetValue<string>());
        }
        finally
        {
            // 临时文件由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public void Load_文件不存在_回退默认配置表()
    {
        var testModuleTypeId = $"TestDefault-{Guid.NewGuid():N}";
        GlobalConfigManager.RegisterConfigType(testModuleTypeId, () =>
        {
            var cfg = new TestConfigBase(testModuleTypeId);
            cfg.SetValue("defaultField", "default");
            return cfg;
        });

        var path = Path.Combine(_fixture.Root, $"missing-{Guid.NewGuid():N}.json");
        try
        {
            GlobalConfigManager.Load(path); // 文件不存在

            var section = GlobalConfigManager.GetSection(testModuleTypeId);
            Assert.NotNull(section); // 默认配置表基底
            Assert.Equal("default", section!["defaultField"]!.GetValue<string>());
        }
        finally
        {
            // 临时文件由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public void 文件节覆盖默认节_缺节由默认表补齐()
    {
        var defaultModule = $"TestDefaultMerge-{Guid.NewGuid():N}";
        GlobalConfigManager.RegisterConfigType(defaultModule, () =>
        {
            var cfg = new TestConfigBase(defaultModule);
            cfg.SetValue("a", "default");
            cfg.SetValue("b", "default");
            return cfg;
        });

        var fileModule = $"TestFileOnly-{Guid.NewGuid():N}";
        var path = Path.Combine(_fixture.Root, $"merge-{Guid.NewGuid():N}.json");
        try
        {
            ConfigJsonIO.SaveFile(path, new JsonObject
            {
                [defaultModule] = new JsonObject { ["a"] = "file" }, // 覆盖 a，缺 b
                [fileModule] = new JsonObject { ["c"] = "file" },    // 文件独有节
            });
            GlobalConfigManager.Load(path);

            var defaultSection = GlobalConfigManager.GetSection(defaultModule);
            Assert.Equal("file", defaultSection!["a"]!.GetValue<string>());      // 文件覆盖默认
            Assert.Equal("default", defaultSection["b"]!.GetValue<string>());    // 默认表补齐缺节
            Assert.NotNull(GlobalConfigManager.GetSection(fileModule));          // 文件节保留
        }
        finally
        {
            // 临时文件由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public void Reload_文件删除后_回退默认配置表()
    {
        var testModuleTypeId = $"TestReloadDefault-{Guid.NewGuid():N}";
        GlobalConfigManager.RegisterConfigType(testModuleTypeId, () =>
        {
            var cfg = new TestConfigBase(testModuleTypeId);
            cfg.SetValue("defaultField", "default");
            return cfg;
        });

        var path = Path.Combine(_fixture.Root, $"reload-missing-{Guid.NewGuid():N}.json");
        try
        {
            ConfigJsonIO.SaveFile(path, new JsonObject
            {
                [testModuleTypeId] = new JsonObject { ["defaultField"] = "file" },
            });
            GlobalConfigManager.Load(path);
            Assert.Equal("file", GlobalConfigManager.GetSection(testModuleTypeId)!["defaultField"]!.GetValue<string>());

            File.Delete(path); // 删除文件
            GlobalConfigManager.Reload();

            Assert.Equal("default", GlobalConfigManager.GetSection(testModuleTypeId)!["defaultField"]!.GetValue<string>());
        }
        finally
        {
            // 临时文件由 TestTempDirFixture 集合结束统一清理
        }
    }
}

public class OrangeAppConfigDefaultTests
{
    [Fact]
    public void 默认实例_含全部字段默认值()
    {
        Assert.Equal(60.0, OrangeAppConfig.Default.DefaultToolTimeout);
        Assert.Equal(1800.0, OrangeAppConfig.Default.DefaultDelegationTimeout);
        Assert.False(OrangeAppConfig.Default.EnableStreaming);
        Assert.False(OrangeAppConfig.Default.EnableGrillMode);
        Assert.False(OrangeAppConfig.Default.StrictAssetMode);
        // workspaceRoot/amsRootDirectory 默认留空（路径边界裁定 2026-08-09：不烘焙绝对路径，
        // 运行时由 Environment 动态回退 exe 目录，保证 exe 移动后功能不变）
        Assert.Equal("", OrangeAppConfig.Default.WorkspaceRoot);
        Assert.Equal("", OrangeAppConfig.Default.AmsRootDirectory);
        // archiveStorePath 保持空（归档与工作区绑定，运行时复用 workspaceRoot 初始化）
        Assert.Equal("", OrangeAppConfig.Default.ArchiveStorePath);
        Assert.Equal("", OrangeAppConfig.Default.WebProxy);
        Assert.Equal(".ams/asset-registry.json", OrangeAppConfig.Default.AssetRegistryPath);
    }

    [Fact]
    public void 创建默认实例副本_不共享黑板()
    {
        var a = OrangeAppConfig.CreateDefaultInstance();
        var b = OrangeAppConfig.CreateDefaultInstance();
        a.WebProxy = "http://x";
        Assert.Equal("http://x", a.WebProxy);
        Assert.Equal("", b.WebProxy); // b 不受 a 影响
    }
}

public class ConfigModuleTests
{
    [Fact]
    public void WorkspaceRoot_未合并时_返回当前目录()
    {
        var agent = TestAgentFactory.Create();
        // 未加载全局配置，WorkspaceRoot 默认为当前目录
        Assert.NotNull(agent.Config!.WorkspaceRoot);
        Assert.True(Path.IsPathRooted(agent.Config.WorkspaceRoot));
    }

    [Fact]
    public void WorkspaceRoot_通过agent级覆盖设置()
    {
        var agent = TestAgentFactory.CreateWithWorkspaceRoot("/custom/workspace");
        Assert.Equal("/custom/workspace", agent.Config!.WorkspaceRoot);
    }

    [Fact]
    public void DefaultToolTimeout_默认60秒()
    {
        var agent = TestAgentFactory.Create();
        Assert.Equal(TimeSpan.FromSeconds(60), agent.Config!.DefaultToolTimeout);
    }

    [Fact]
    public void GetByModuleType_按类型查配置()
    {
        var agent = TestAgentFactory.Create();
        // ConfigModule 自己的 InstanceId 对应的配置应存在
        var config = agent.Config!.GetByInstanceId(agent.Config.InstanceId);
        Assert.NotNull(config);
    }

    [Fact]
    public void ConfigSystem_已创建()
    {
        var agent = TestAgentFactory.Create();
        Assert.NotNull(agent.Config!.ConfigSystem);
    }

    [Fact]
    public void 归档序列化_配置字典往返()
    {
        var agent = TestAgentFactory.CreateWithWorkspaceRoot("/archive/test");
        // 使用 agent 自己的 ArchiveStore（TestStore）
        var archiveStore = agent.Archive!.Store;
        var archiveSystem = agent.Archive!.ArchiveSystem!;
        var archiveId = archiveSystem.Archive(agent, ArchiveReason.RuntimeInterrupted);

        // 销毁原 agent 释放 AgentRegistry 注册
        agent.Destroy();

        // 读档重建
        var restored = AgentBuilder.Load(archiveId, archiveStore);

        // 验证 WorkspaceRoot 通过内联快照恢复
        Assert.Equal("/archive/test", restored.Config!.WorkspaceRoot);
    }
}

public class TaskConfigModuleTests
{
    [Fact]
    public void SetConfig_GetConfig_基本CRUD()
    {
        var module = new TaskConfigModule();
        var cfg = new TestConfigBase("TestModule");
        cfg.SetValue("key", "value");

        module.SetConfig("TestModule", cfg);

        var retrieved = module.GetConfig("TestModule");
        Assert.NotNull(retrieved);
        Assert.Equal("value", retrieved!.Get<string>("key"));
    }

    [Fact]
    public void GetConfig_不存在返回null()
    {
        var module = new TaskConfigModule();
        Assert.Null(module.GetConfig("NonExistent"));
    }

    [Fact]
    public void 普通模块注册路径()
    {
        var agent = TestAgentFactory.Create();
        var taskConfig = new TaskConfigModule();
        taskConfig.Register(agent);

        var found = agent.GetModule<TaskConfigModule>();
        Assert.NotNull(found);
    }

    [Fact]
    public void 归档序列化_往返()
    {
        var agent = TestAgentFactory.Create();
        var taskConfig = new TaskConfigModule();
        var cfg = new TestConfigBase("TestModule");
        cfg.SetValue("key", "value");
        taskConfig.SetConfig("TestModule", cfg);
        taskConfig.Register(agent);

        // 使用 agent 自己的 ArchiveStore
        var archiveStore = agent.Archive!.Store;
        var archiveSystem = agent.Archive!.ArchiveSystem!;
        var archiveId = archiveSystem.Archive(agent, ArchiveReason.RuntimeInterrupted);

        // 销毁原 agent 释放 AgentRegistry 注册
        agent.Destroy();

        var restored = AgentBuilder.Load(archiveId, archiveStore);
        var restoredTaskConfig = restored.GetModule<TaskConfigModule>();
        Assert.NotNull(restoredTaskConfig);
        var restoredCfg = restoredTaskConfig!.GetConfig("TestModule");
        Assert.NotNull(restoredCfg);
        Assert.Equal("value", restoredCfg!.Get<string>("key"));
    }
}

[Collection("ams-tests")]
public class ConfigSystemMergeTests
{
    private readonly TestTempDirFixture _fixture;

    public ConfigSystemMergeTests(TestTempDirFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public void 首次合并延迟到Agent构造末尾()
    {
        // Agent 构造完成后，ConfigSystem 已执行 InitialMerge
        var agent = TestAgentFactory.Create();
        // 合并后 ConfigModule 的 _configs 应包含 ConfigModule 自身 InstanceId 的配置
        var ownConfig = agent.Config!.GetByInstanceId(agent.Config.InstanceId);
        Assert.NotNull(ownConfig);
    }

    [Fact]
    public void agent级覆盖_最高优先级()
    {
        var agent = TestAgentFactory.CreateWithWorkspaceRoot("/agent/override");
        // agent 级覆盖设置的 WorkspaceRoot 应生效
        Assert.Equal("/agent/override", agent.Config!.WorkspaceRoot);
    }

    [Fact]
    public void Reload_重新合并()
    {
        var agent = TestAgentFactory.Create();
        var originalTimeout = agent.Config!.DefaultToolTimeout;

        // 设置 agent 级覆盖
        var overrideCfg = new TestConfigBase("ConfigModule");
        overrideCfg.SetDefaultToolTimeout(120);
        agent.Config.SetAgentOverride("ConfigModule", overrideCfg);

        // Reload 重新合并
        agent.Config.ConfigSystem?.Reload();

        Assert.Equal(TimeSpan.FromSeconds(120), agent.Config.DefaultToolTimeout);
    }

    [Fact]
    public void 两阶段合并_TaskConfigModule注册后Remerge补任务级()
    {
        var agent = TestAgentFactory.Create();

        // 首次合并时 TaskConfigModule 未注册 → 任务级不生效
        var timeoutBefore = agent.Config!.DefaultToolTimeout;

        // 注册 TaskConfigModule + 设置任务级覆盖
        var taskConfig = new TaskConfigModule();
        var cfg = new TestConfigBase("ConfigModule");
        cfg.SetDefaultToolTimeout(300);
        taskConfig.SetConfig("ConfigModule", cfg);
        taskConfig.Register(agent);

        // Remerge 补合并任务级
        agent.Config.ConfigSystem?.Remerge();

        // 任务级覆盖应生效
        Assert.Equal(TimeSpan.FromSeconds(300), agent.Config.DefaultToolTimeout);
    }

    [Fact]
    public void 两阶段合并_子AgentRemerge后继承父任务级()
    {
        // 父 Agent + TaskConfigModule + Remerge
        var parent = TestAgentFactory.Create();
        var parentTaskConfig = new TaskConfigModule();
        var parentCfg = new TestConfigBase("ConfigModule");
        parentCfg.SetDefaultToolTimeout(500);
        parentTaskConfig.SetConfig("ConfigModule", parentCfg);
        parentTaskConfig.Register(parent);
        parent.Config?.ConfigSystem?.Remerge();

        // 子 Agent 构造（首次合并，无 DelegationModule，无任务级继承）
        var child = TestAgentFactory.Create();

        // 首次合并时子 Agent 无 DelegationModule → 无法向上搜索 → 任务级不生效
        Assert.Equal(TimeSpan.FromSeconds(60), child.Config!.DefaultToolTimeout);

        // 注册 DelegationModule（指向父 Agent）
        var delegationModule = new DelegationModule("test-del", "TestDelegation", "test delegation", new CancellationTokenSource(), parent.Id);
        delegationModule.Register(child);

        // Remerge 补合并——现在有父链，可以向上搜索父 Agent 的 TaskConfigModule
        child.Config?.ConfigSystem?.Remerge();

        // 任务级覆盖应从父 Agent 继承
        Assert.Equal(TimeSpan.FromSeconds(500), child.Config!.DefaultToolTimeout);
    }

    [Fact]
    public void RoleConfigs_多模块覆盖_同时覆盖ConfigModule和AgentFlowModule()
    {
        // 自定义 Role，同时覆盖两个模块类型的配置
        var role = MultiModuleOverrideRole.Definition;

        // 直接 CreateRoleModule（无需注册到 Registry）
        var roleModule = RoleModule.CreateFrom(role);

        var config = new ConfigModule();
        var options = new AgentOptions(
            config, roleModule, new InstructionModule(), new ContextManagerModule(),
            new ConversationModule(), new AiServiceModule(new AiServiceManager()),
            new ToolRegistryModule(), new DelegationHandlerModule(),


            new ArchiveModule(TestAgentFactory.TestStore), new AgentFlowModule());

        var agent = AgentBuilder.Create(options);

        // ConfigModule 级覆盖应生效
        Assert.Equal("/role/workspace", agent.Config!.WorkspaceRoot);

        // AgentFlowModule 级覆盖应生效（通过 GetByModuleType 查询）
        var flowConfig = agent.Config!.GetByModuleType<ConfigBase>("AgentFlowModule");
        Assert.NotNull(flowConfig);
        Assert.Equal(30.0, flowConfig!.Get<double>("maxTurns"));
    }

    [Fact]
    public void DelegationConfigs_多模块覆盖_注入子Agent多个agent级特例()
    {
        // 自定义委托定义，同时覆盖两个模块类型
        var delegation = MultiModuleOverrideDelegation.Definition;

        // 组装子 Agent options（模拟 DelegationHandlerSystem.AssembleChildOptions）
        var roleDefinition = GeneralBusinessRole.Definition;
        var config = new ConfigModule();

        // 注入委托定义级配置为 agent 级特例覆盖（多模块）——DelegationConfigs 为测试静态字典（ConfigBase 实例）
        foreach (var (moduleTypeId, cfg) in MultiModuleOverrideDelegation.DelegationConfigs)
            config.SetAgentOverride(moduleTypeId, cfg);

        var role = RoleModule.CreateFrom(roleDefinition);
        var options = new AgentOptions(
            config, role, new InstructionModule(), new ContextManagerModule(),
            new ConversationModule(), new AiServiceModule(new AiServiceManager()),
            new ToolRegistryModule(), new DelegationHandlerModule(),


            new ArchiveModule(TestAgentFactory.TestStore), new AgentFlowModule());

        var child = AgentBuilder.Create(options);

        // ConfigModule 级覆盖
        Assert.Equal("/delegation/workspace", child.Config!.WorkspaceRoot);

        // AgentFlowModule 级覆盖
        var flowConfig = child.Config!.GetByModuleType<ConfigBase>("AgentFlowModule");
        Assert.NotNull(flowConfig);
        Assert.Equal(50.0, flowConfig!.Get<double>("maxTurns"));
    }

    [Fact]
    public void 四层优先级链_框架级60_任务级90_Role级120_agent级30_最终30()
    {
        // 1. 框架级：通过 GlobalConfigManager 加载
        var configPath = Path.Combine(_fixture.Root, $"four-layer-{Guid.NewGuid():N}.json");
        try
        {
            ConfigJsonIO.SaveFile(configPath, new JsonObject
            {
                ["ConfigModule"] = new JsonObject { ["defaultToolTimeout"] = 60.0 },
            });
            GlobalConfigManager.Load(configPath);

            // 2. Role 级：自定义 Role 覆盖 ConfigModule defaultToolTimeout=120
            var role = FourLayerTestRole.Definition;
            var roleModule = RoleModule.CreateFrom(role);

            // 3. agent 级覆盖（最高优先级）=30
            var config = new ConfigModule();
            var agentOverride = new TestConfigBase("ConfigModule");
            agentOverride.SetDefaultToolTimeout(30);
            config.SetAgentOverride("ConfigModule", agentOverride);

            var options = new AgentOptions(
                config, roleModule, new InstructionModule(), new ContextManagerModule(),
                new ConversationModule(), new AiServiceModule(new AiServiceManager()),
                new ToolRegistryModule(), new DelegationHandlerModule(),
    

                new ArchiveModule(TestAgentFactory.TestStore), new AgentFlowModule());

            var agent = AgentBuilder.Create(options);
            // InitialMerge 已执行：框架级 60 → Role 级 120 → agent 级 30
            // 此时无 TaskConfigModule，任务级不生效

            // 4. 任务级：注册 TaskConfigModule defaultToolTimeout=90
            var taskConfig = new TaskConfigModule();
            var taskCfg = new TestConfigBase("ConfigModule");
            taskCfg.SetDefaultToolTimeout(90);
            taskConfig.SetConfig("ConfigModule", taskCfg);
            taskConfig.Register(agent);

            // Remerge 补合并任务级
            agent.Config?.ConfigSystem?.Remerge();

            // 最终结果应为 30（agent 级最高优先级覆盖所有层）
            Assert.Equal(TimeSpan.FromSeconds(30), agent.Config!.DefaultToolTimeout);
        }
        finally
        {
            // 临时文件由 TestTempDirFixture 集合结束统一清理
        }
    }

    [Fact]
    public void 四层优先级链_移除agent级后_Role级120生效()
    {
        var configPath = Path.Combine(_fixture.Root, $"four-layer-no-agent-{Guid.NewGuid():N}.json");
        try
        {
            ConfigJsonIO.SaveFile(configPath, new JsonObject
            {
                ["ConfigModule"] = new JsonObject { ["defaultToolTimeout"] = 60.0 },
            });
            GlobalConfigManager.Load(configPath);

            var role = FourLayerTestRole.Definition;
            var roleModule = RoleModule.CreateFrom(role);

            // 无 agent 级覆盖
            var config = new ConfigModule();
            var options = new AgentOptions(
                config, roleModule, new InstructionModule(), new ContextManagerModule(),
                new ConversationModule(), new AiServiceModule(new AiServiceManager()),
                new ToolRegistryModule(), new DelegationHandlerModule(),
    

                new ArchiveModule(TestAgentFactory.TestStore), new AgentFlowModule());

            var agent = AgentBuilder.Create(options);
            // 框架级 60 → Role 级 120 → 无 agent 级 → 最终 120
            Assert.Equal(TimeSpan.FromSeconds(120), agent.Config!.DefaultToolTimeout);
        }
        finally
        {
            // 临时文件由 TestTempDirFixture 集合结束统一清理
        }
    }
}

/// <summary>
/// 测试用 Role——覆盖 ConfigModule defaultToolTimeout=120（四层优先级测试用）。
/// POCO 定义，RoleConfigs 为黑板 JSON（ConfigBase.Serialize()）。
/// </summary>
file static class FourLayerTestRole
{
    public static RoleDefinition Definition { get; } = Build();

    private static RoleDefinition Build()
    {
        var cfg = new TestConfigBase("ConfigModule");
        cfg.SetDefaultToolTimeout(120);
        return new RoleDefinition
        {
            RoleId = "FourLayerTestRole",
            Name = "四层优先级测试Role",
            PromptText = "test",
            AllowedDelegationTypes = new List<string>(),
            AllowedToolNames = new List<string>(),
            RoleConfigs = new Dictionary<string, JsonObject>
            {
                ["ConfigModule"] = cfg.Serialize(),
            },
        };
    }
}

/// <summary>
/// 测试用 Role——同时覆盖 ConfigModule 和 AgentFlowModule 两个模块类型。
/// POCO 定义，RoleConfigs 为黑板 JSON（ConfigBase.Serialize()）。
/// </summary>
file static class MultiModuleOverrideRole
{
    public static RoleDefinition Definition { get; } = Build();

    private static RoleDefinition Build()
    {
        var configModuleCfg = new TestConfigBase("ConfigModule");
        configModuleCfg.SetWorkspaceRoot("/role/workspace");

        var flowModuleCfg = new TestConfigBase("AgentFlowModule");
        flowModuleCfg.SetValue("maxTurns", 30.0);

        return new RoleDefinition
        {
            RoleId = "MultiModuleOverrideRole",
            Name = "多模块覆盖测试Role",
            PromptText = "test prompt",
            AllowedDelegationTypes = new List<string>(),
            AllowedToolNames = new List<string>(),
            RoleConfigs = new Dictionary<string, JsonObject>
            {
                ["ConfigModule"] = configModuleCfg.Serialize(),
                ["AgentFlowModule"] = flowModuleCfg.Serialize(),
            },
        };
    }
}

/// <summary>
/// 测试用委托定义——同时覆盖 ConfigModule 和 AgentFlowModule 两个模块类型。
/// POCO 定义 + 静态 DelegationConfigs（ConfigBase 实例，测试注入 agent 级特例用）。
/// </summary>
file static class MultiModuleOverrideDelegation
{
    /// <summary>测试专用：委托定义级配置覆盖（ConfigBase 实例，直接 SetAgentOverride）。</summary>
    public static readonly IReadOnlyDictionary<string, ConfigBase> DelegationConfigs = BuildDelegationConfigs();

    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "MultiModuleOverrideDelegation",
        Name = "多模块覆盖测试委托",
        Description = "test",
        DelegationCategory = DelegationCategory.Delivery,
        WorkflowPrompt = null,
    };

    private static IReadOnlyDictionary<string, ConfigBase> BuildDelegationConfigs()
    {
        var configModuleCfg = new TestConfigBase("ConfigModule");
        configModuleCfg.SetWorkspaceRoot("/delegation/workspace");

        var flowModuleCfg = new TestConfigBase("AgentFlowModule");
        flowModuleCfg.SetValue("maxTurns", 50.0);

        return new Dictionary<string, ConfigBase>
        {
            ["ConfigModule"] = configModuleCfg,
            ["AgentFlowModule"] = flowModuleCfg,
        };
    }
}

