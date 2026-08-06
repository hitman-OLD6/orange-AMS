using Orange.Ams;
using Orange.Ams.AiService;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams.Tests.TestHelpers;

/// <summary>
/// 测试用 Agent 工厂——构造最小化 Agent 实例用于工具执行测试。
/// 通过 AgentBuilder.Create 统一入口创建，无需 InternalsVisibleTo。
/// </summary>
public static class TestAgentFactory
{
    /// <summary>测试用共享存档存储（InMemory）。</summary>
    public static IArchiveStore TestStore { get; } = new InMemoryArchiveStore();

    /// <summary>创建测试用 Agent，使用空壳模块。</summary>
    public static Agent Create()
    {
        var manager = new AiServiceManager();
        var conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();

        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(GeneralBusinessRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),


            new ArchiveModule(TestStore),
            new AgentFlowModule());

        var agent = AgentBuilder.Create(options);

        // Agent 构造函数自动注册 Role/Instruction/Conversation 贡献者
        return agent;
    }

    /// <summary>创建测试用 Agent，指定 WorkspaceRoot（通过 agent 级特例覆盖设置）。</summary>
    public static Agent CreateWithWorkspaceRoot(string workspaceRoot)
    {
        var manager = new AiServiceManager();
        var conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();
        var config = new ConfigModule();

        // 通过 agent 级特例覆盖设置 WorkspaceRoot（ConfigSystem 合并时最高优先级）
        config.SetAgentOverride("ConfigModule", CreateWorkspaceConfig(workspaceRoot));

        var options = new AgentOptions(
            config,
            RoleModule.CreateFrom(GeneralBusinessRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            new AiServiceModule(manager),
            new ToolRegistryModule(),
            new DelegationHandlerModule(),


            new ArchiveModule(TestStore),
            new AgentFlowModule());

        return AgentBuilder.Create(options);
    }

    /// <summary>创建包含 workspaceRoot 的 ConfigBase（测试辅助）。</summary>
    private static Orange.Ams.Config.ConfigBase CreateWorkspaceConfig(string workspaceRoot)
    {
        var cfg = new TestConfigBase("ConfigModule");
        cfg.SetWorkspaceRoot(workspaceRoot);
        return cfg;
    }

    /// <summary>创建测试用 Agent，使用指定的 ToolRegistryModule。</summary>
    public static Agent CreateWithToolRegistry(ToolRegistryModule toolRegistry)
    {
        var manager = new AiServiceManager();
        var conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();

        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(GeneralBusinessRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            new AiServiceModule(manager),
            toolRegistry,
            new DelegationHandlerModule(),


            new ArchiveModule(TestStore),
            new AgentFlowModule());

        var agent = AgentBuilder.Create(options);
        return agent;
    }

    /// <summary>
    /// 创建测试用 Agent，加载真实 DeepSeek API 配置。
    /// 用于端到端流程测试。
    /// </summary>
    [Obsolete("使用相对路径，后期引入框架配置后重写")]
    public static Agent CreateWithDeepSeek(ToolRegistryModule? toolRegistry = null)
    {
        var amsRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var manager = new AiServiceManager();
        manager.LoadFromDirectory(amsRoot);

        var conversation = new ConversationModule();
        var contextManager = new ContextManagerModule();
        toolRegistry ??= new ToolRegistryModule();

        var options = new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(GeneralBusinessRole.Definition),
            new InstructionModule(),
            contextManager,
            conversation,
            new AiServiceModule(manager),
            toolRegistry,
            new DelegationHandlerModule(),


            new ArchiveModule(TestStore),
            new AgentFlowModule());

        var agent = AgentBuilder.Create(options);
        return agent;
    }

    /// <summary>
    /// 注册 GetCurrentTime 默认工具（测试用）。
    /// 从 DebugSystem.RegisterDefaultTool 迁移。
    /// </summary>
    public static void RegisterGetCurrentTime(ToolRegistryModule registry)
    {
        var tool = new ToolFunctionFromDelegate(
            "basis",
            "GetCurrentTime",
            "获取指定时区的当前日期和时间",
            new List<ToolParameter>
            {
                new("timezone", "IANA 格式时区名（如 Asia/Shanghai、America/New_York）", typeof(string)),
            },
            typeof(string),
            (ctx, ct) =>
            {
                var timezone = ctx.GetArgument<string>("timezone") ?? "UTC";
                try
                {
                    var tz = TimeZoneInfo.FindSystemTimeZoneById(timezone);
                    var now = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, tz);
                    var result = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        datetime = now.ToString("yyyy-MM-dd HH:mm:ss zzz"),
                        timezone = timezone,
                    });
                    return Task.FromResult(ToolResult.Success(ctx.ToolCallId, result));
                }
                catch (Exception ex)
                {
                    return Task.FromResult(ToolResult.Error(ctx.ToolCallId, $"无法找到时区 '{timezone}': {ex.Message}"));
                }
            });
        registry.Register(tool);
    }
}

/// <summary>
/// 测试用 ConfigBase 子类——暴露 public setter 供测试设置配置字段。
/// </summary>
public sealed class TestConfigBase : Orange.Ams.Config.ConfigBase
{
    public TestConfigBase(string moduleTypeId) : base(moduleTypeId) { }

    public void SetWorkspaceRoot(string workspaceRoot)
        => Set("workspaceRoot", workspaceRoot);

    public void SetDefaultToolTimeout(double seconds)
        => Set("defaultToolTimeout", seconds);

    public void SetValue(string key, object? value)
        => Set(key, value);
}
