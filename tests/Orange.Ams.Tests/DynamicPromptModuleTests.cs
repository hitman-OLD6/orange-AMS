using Orange.Ams;
using Orange.Ams.Assets;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 动态提示词模块测试——验证脚本 Build 合并、编译失败降级、执行异常不阻断、归档/读档恢复、hook 加载。
/// </summary>
public class DynamicPromptModuleTests
{
    private static readonly string FixtureDir =
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "DynamicPrompt");

    private static string Fixture(string name) => Path.Combine(FixtureDir, name);

    private static Agent CreateAgentWithDynamicPrompt(out ContextManagerModule contextManager, out ConversationModule conversation)
    {
        var manager = new AiService.AiServiceManager();
        conversation = new ConversationModule();
        contextManager = new ContextManagerModule();

        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(GeneralBusinessRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),
            new ArchiveModule(TestAgentFactory.TestStore),
            new AgentFlowModule());
        return AgentBuilder.Create(options);
    }

    private static List<string> BuildMessageContents(Agent agent)
    {
        var buildSystem = new ContextBuildSystem(agent.ContextManager!, agent);
        var request = buildSystem.Execute();
        return request.Messages
            .SelectMany(m => m.Fragments)
            .Select(f => f.Content)
            .ToList();
    }

    [Fact]
    public void Build_脚本返回操作列表_操作被合并到容器()
    {
        var agent = CreateAgentWithDynamicPrompt(out var contextManager, out _);
        var module = new DynamicPromptModule { ScriptPath = Fixture("prompt-list.csx") };
        module.Register(agent);
        contextManager.RegisterContributor(module);

        var contents = BuildMessageContents(agent);
        Assert.Contains(contents, c => c.Contains("列表形式"));
    }

    [Fact]
    public void Build_脚本返回操作容器_操作被合并到容器()
    {
        var agent = CreateAgentWithDynamicPrompt(out var contextManager, out _);
        var module = new DynamicPromptModule { ScriptPath = Fixture("prompt-container.csx") };
        module.Register(agent);
        contextManager.RegisterContributor(module);

        var contents = BuildMessageContents(agent);
        Assert.Contains(contents, c => c.Contains("容器形式"));
    }

    [Fact]
    public void Build_脚本编译失败_降级不贡献且不抛异常()
    {
        var agent = CreateAgentWithDynamicPrompt(out var contextManager, out _);
        var module = new DynamicPromptModule { ScriptPath = Fixture("broken.csx") };
        module.Register(agent);
        contextManager.RegisterContributor(module);

        // 首次构建：编译失败，模块不贡献，构建不抛异常
        var contents = BuildMessageContents(agent);
        Assert.DoesNotContain(contents, c => c.Contains("broken-marker"));

        // 二次构建：失败标记生效，不再重试编译，仍正常
        var contents2 = BuildMessageContents(agent);
        Assert.DoesNotContain(contents2, c => c.Contains("broken-marker"));
    }

    [Fact]
    public void Build_脚本执行异常_不阻断上下文构建()
    {
        var agent = CreateAgentWithDynamicPrompt(out var contextManager, out _);
        var module = new DynamicPromptModule { ScriptPath = Fixture("throws.csx") };
        module.Register(agent);
        contextManager.RegisterContributor(module);

        // 不抛异常，无注入（执行异常被吞掉）
        var contents = BuildMessageContents(agent);
        Assert.DoesNotContain(contents, c => c.Contains("脚本执行异常"));
    }

    [Fact]
    public void Build_未配置脚本路径_模块不贡献()
    {
        var agent = CreateAgentWithDynamicPrompt(out var contextManager, out _);
        var module = new DynamicPromptModule(); // ScriptPath 为 null
        module.Register(agent);
        contextManager.RegisterContributor(module);

        var contents = BuildMessageContents(agent);
        Assert.DoesNotContain(contents, c => c.Contains("动态提示词"));
    }

    [Fact]
    public void 归档读档_脚本路径恢复_惰性编译后构建注入()
    {
        var agent = CreateAgentWithDynamicPrompt(out var contextManager, out _);
        var module = new DynamicPromptModule { ScriptPath = Fixture("prompt-list.csx") };
        module.Register(agent);
        contextManager.RegisterContributor(module);

        // 归档（模块参与序列化，脚本路径被持久化）
        var archiveSystem = agent.Archive!.ArchiveSystem!;
        var archiveId = archiveSystem.Archive(agent, ArchiveReason.RuntimeInterrupted);
        var store = agent.Archive!.Store;

        // 读档（先清注册表避免 Id 冲突）
        AgentRegistry.Clear();
        var loaded = ArchiveSystem.BuildAgentFromArchive(store, store.Load(archiveId)!, toolSourceAgent: agent);

        // 读档后模块恢复（含脚本路径）并自动注册为上下文贡献者；首次 Build 惰性编译
        var restored = loaded.GetModule<DynamicPromptModule>();
        Assert.NotNull(restored);
        Assert.Equal(Fixture("prompt-list.csx"), restored!.ScriptPath);

        var contents = BuildMessageContents(loaded);
        Assert.Contains(contents, c => c.Contains("列表形式"));
    }

    [Fact]
    public void Hook脚本_加载模块_构建含动态提示词()
    {
        var agent = CreateAgentWithDynamicPrompt(out _, out _);

        // 构造委托定义：dynamicPromptScript + Hooks.onChildCreated
        var typeId = "TestDynamicPrompt_" + Guid.NewGuid().ToString("N")[..8];
        var def = new DelegationDefinition
        {
            TypeId = typeId,
            Name = "动态提示词测试委托",
            Description = "测试",
            DynamicPromptScript = Fixture("prompt-list.csx"),
            Hooks = new Dictionary<string, string>
            {
                ["onChildCreated"] = Fixture("hook-load.csx"),
            },
        };
        DelegationTypeRegistry.Register(def);

        // 触发子 agent 初始化 hook（onChildCreated）
        var ctx = new ScriptHookContext
        {
            Agent = agent,
            DelegationTypeId = typeId,
            DelegationJson = "{}",
        };
        ScriptHookRunner.Run(def, "onChildCreated", ctx);

        // hook 脚本创建模块并注册为上下文贡献者
        var module = agent.GetModule<DynamicPromptModule>();
        Assert.NotNull(module);
        Assert.Equal(Fixture("prompt-list.csx"), module!.ScriptPath);

        var contents = BuildMessageContents(agent);
        Assert.Contains(contents, c => c.Contains("列表形式"));
    }

    [Fact]
    public void Hook脚本_重复触发_幂等不重复注册()
    {
        var agent = CreateAgentWithDynamicPrompt(out _, out _);

        var typeId = "TestDynamicPromptIdem_" + Guid.NewGuid().ToString("N")[..8];
        var def = new DelegationDefinition
        {
            TypeId = typeId,
            Name = "幂等测试委托",
            Description = "测试",
            DynamicPromptScript = Fixture("prompt-list.csx"),
            Hooks = new Dictionary<string, string>
            {
                ["onChildCreated"] = Fixture("hook-load.csx"),
            },
        };
        DelegationTypeRegistry.Register(def);

        var ctx = new ScriptHookContext
        {
            Agent = agent,
            DelegationTypeId = typeId,
            DelegationJson = "{}",
        };
        // 首次触发（模拟 onChildCreated）
        ScriptHookRunner.Run(def, "onChildCreated", ctx);
        // 再次触发（模拟 onChildRestored 恢复场景——模块已由存档恢复）
        ScriptHookRunner.Run(def, "onChildCreated", ctx);

        // 幂等守卫保证只注册一个模块实例
        Assert.Single(agent.GetModules<DynamicPromptModule>());
    }
}
