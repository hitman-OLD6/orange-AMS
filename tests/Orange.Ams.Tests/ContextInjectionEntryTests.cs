using Orange.Ams;
using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Modules;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 上下文注入条目测试——验证上下文注入条目经后处理模块获得与对话历史一致的 Role 可见性过滤。
/// </summary>
public class ContextInjectionEntryTests
{
    /// <summary>
    /// 测试用贡献者——注入指定 section 的指定 ContainerEntry（优先度 200，早于后处理 280）。
    /// </summary>
    [ContextContributor(200)]
    private sealed class InjectionTestContributor : ModuleBase, IContextContributor
    {
        private readonly string _section;
        private readonly ContainerEntry _entry;

        public InjectionTestContributor(string section, ContainerEntry entry)
        {
            _section = section;
            _entry = entry;
        }

        public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
        {
            operations.Add(new InjectOperation(_section, _entry));
            return operations;
        }
    }

    /// <summary>测试用委托后端模块——重载虚方法记录调用 + 注册自定义 tag。</summary>
    private sealed class TestDelegationBackendModule : DelegationBackendModule
    {
        public bool RegisterCalled { get; private set; }

        public TestDelegationBackendModule() : base("test-delegation", "TestDelegation") { }

        protected internal override void RegisterInjectionVisibilityHandler(RecordPostProcessModule postProcess)
        {
            RegisterCalled = true;
            base.RegisterInjectionVisibilityHandler(postProcess);
        }
    }

    private static Agent CreateAgent(out ContextManagerModule contextManager)
    {
        var manager = new AiServiceManager();
        contextManager = new ContextManagerModule();

        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(GeneralBusinessRole.Definition),
            new InstructionModule(),
            contextManager,
            new ConversationModule(),
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),
            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule());
        var agent = AgentBuilder.Create(options);
        return agent;
    }

    /// <summary>构造上下文注入条目（指定 ownerID + tag）。</summary>
    private static ContextInjectionEntry MakeEntry(string ownerRoleId, string content, string tag = "")
        => new(
            "build-" + Guid.NewGuid().ToString("N"),
            new UserRecord(Guid.NewGuid().ToString("N"), content, DateTime.UtcNow, ownerRoleId),
            tag);

    /// <summary>构建上下文并返回全部消息内容拼接。</summary>
    private static string BuildAll(Agent agent)
    {
        var buildSystem = new ContextBuildSystem(agent.ContextManager!, agent);
        var request = buildSystem.Execute();
        return string.Join("\n", request.Messages.Select(m => string.Join("", m.Fragments.Select(f => f.Content))));
    }

    [Fact]
    public void 注入条目_ownerID为ContextManagerRole_当前role非ContextManagerRole_被移除()
    {
        var agent = CreateAgent(out var contextManager);
        // agent 当前 role = GeneralBusinessRole（非 ContextManagerRole）
        contextManager.RegisterContributor(new InjectionTestContributor(
            "conversation", MakeEntry("ContextManagerRole", "SECRET_MARKER")));

        var output = BuildAll(agent);
        Assert.DoesNotContain("SECRET_MARKER", output);
    }

    [Fact]
    public void 注入条目_ownerID为当前role_保留()
    {
        var agent = CreateAgent(out var contextManager);
        contextManager.RegisterContributor(new InjectionTestContributor(
            "conversation", MakeEntry("GeneralBusinessRole", "VISIBLE_MARKER")));

        var output = BuildAll(agent);
        Assert.Contains("VISIBLE_MARKER", output);
    }

    [Fact]
    public void 注入条目_未注册tag_走默认handler_按ownerID过滤()
    {
        var agent = CreateAgent(out var contextManager);
        // skill 窗口场景：tag="skill-window" 未注册 handler，走默认兜底
        contextManager.RegisterContributor(new InjectionTestContributor(
            "document", MakeEntry("ContextManagerRole", "SKILL_SECRET", "skill-window")));
        contextManager.RegisterContributor(new InjectionTestContributor(
            "document", MakeEntry("GeneralBusinessRole", "SKILL_VISIBLE", "skill-window")));

        var output = BuildAll(agent);
        Assert.DoesNotContain("SKILL_SECRET", output);
        Assert.Contains("SKILL_VISIBLE", output);
    }

    [Fact]
    public void 注入条目_已注册tag_按自定义handler路由()
    {
        var agent = CreateAgent(out var contextManager);
        var postProcess = agent.GetModule<RecordPostProcessModule>();
        Assert.NotNull(postProcess);

        // 自定义 handler：仅 ownerID=="SpecialRole" 保留
        postProcess!.RegisterInjectionVisibilityHandler("custom-tag",
            static (entry, _) => entry.Record.OwnerRoleId == "SpecialRole");

        contextManager.RegisterContributor(new InjectionTestContributor(
            "document", MakeEntry("SpecialRole", "CUSTOM_KEEP", "custom-tag")));
        contextManager.RegisterContributor(new InjectionTestContributor(
            "document", MakeEntry("OtherRole", "CUSTOM_DROP", "custom-tag")));

        var output = BuildAll(agent);
        Assert.Contains("CUSTOM_KEEP", output);
        Assert.DoesNotContain("CUSTOM_DROP", output);
    }

    [Fact]
    public void SkillModule_注入上下文注入条目_ContextManagerRole_被过滤()
    {
        var agent = CreateAgent(out var contextManager);
        var skill = new Orange.Ams.Skills.SkillModule("TestSkill", "测试skill", "SKILL_WINDOW_MARKER", "ContextManagerRole");
        skill.Register(agent);
        contextManager.RegisterContributor(skill);

        var output = BuildAll(agent);
        Assert.DoesNotContain("SKILL_WINDOW_MARKER", output);
    }

    [Fact]
    public void RegisterBackendModule_触发虚方法_注册delegation_report_handler()
    {
        var agent = CreateAgent(out var contextManager);
        var backend = new TestDelegationBackendModule();

        agent.RegisterBackendModule(backend);

        Assert.True(backend.RegisterCalled);

        // 虚方法已注册 "delegation-report" handler → ownerID=ContextManagerRole 的汇报被过滤
        contextManager.RegisterContributor(new InjectionTestContributor(
            "conversation", MakeEntry("ContextManagerRole", "REPORT_SECRET", "delegation-report")));
        contextManager.RegisterContributor(new InjectionTestContributor(
            "conversation", MakeEntry("GeneralBusinessRole", "REPORT_VISIBLE", "delegation-report")));

        var output = BuildAll(agent);
        Assert.DoesNotContain("REPORT_SECRET", output);
        Assert.Contains("REPORT_VISIBLE", output);
    }

    [Fact]
    public void OnDestroy_注销delegation_report_handler()
    {
        var agent = CreateAgent(out _);
        var postProcess = agent.GetModule<RecordPostProcessModule>();
        Assert.NotNull(postProcess);

        var backend = new TestDelegationBackendModule();
        agent.RegisterBackendModule(backend);

        backend.OnDestroy();

        // 注销后 Unregister 返回 false（已不存在）
        Assert.False(postProcess!.UnregisterInjectionVisibilityHandler("delegation-report"));
    }

    [Fact]
    public void 内部委托汇报_ownerID为OriginRoleId_切回原role后可见()
    {
        var agent = CreateAgent(out var contextManager);
        // 模拟内部委托后端：TargetRoleId=ContextManagerRole，OriginRoleId=GeneralBusinessRole
        var backend = new InternalDelegationBackendModule("internal-1", "ContextMaintenance", "ContextManagerRole")
        {
            OriginRoleId = "GeneralBusinessRole",
        };
        agent.RegisterBackendModule(backend);

        // WriteReport 时快照 ownerID（当前 agent role = GeneralBusinessRole，与 OriginRoleId 一致）
        backend.WriteReport("Success", """{"result":"internal_report_marker"}""");
        Assert.Equal("GeneralBusinessRole", backend.ReportOwnerRoleId);

        // 当前 role 切回 OriginRoleId（agent 当前 role 已是 GeneralBusinessRole）→ 汇报可见
        contextManager.RegisterContributor(new InjectionTestContributor(
            "conversation", new ContextInjectionEntry(
                "build-report",
                new UserRecord("rec-report", "INTERNAL_REPORT_VISIBLE", DateTime.UtcNow, backend.ReportOwnerRoleId!),
                "delegation-report")));

        var output = BuildAll(agent);
        Assert.Contains("INTERNAL_REPORT_VISIBLE", output);
    }

    [Fact]
    public void 内部委托汇报_归属OriginRoleId而非ContextManagerRole()
    {
        // 验证：若 WriteReport 时 ownerID 被快照为 OriginRoleId，则即使后端 TargetRoleId 是 ContextManagerRole，
        // 汇报也不会被 ContextManagerRole 隐藏规则误伤
        var agent = CreateAgent(out _);
        var backend = new InternalDelegationBackendModule("internal-2", "ContextMaintenance", "ContextManagerRole")
        {
            OriginRoleId = "GeneralBusinessRole",
        };
        agent.RegisterBackendModule(backend);
        backend.WriteReport("Success", """{"result":"ok"}""");

        // 断言：ReportOwnerRoleId 是 OriginRoleId 而非 TargetRoleId（ContextManagerRole）
        Assert.NotEqual("ContextManagerRole", backend.ReportOwnerRoleId);
        Assert.Equal("GeneralBusinessRole", backend.ReportOwnerRoleId);
    }
}
