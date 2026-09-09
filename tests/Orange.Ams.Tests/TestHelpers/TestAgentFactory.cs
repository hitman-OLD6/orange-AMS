using Orange.Ams;
using Orange.Ams.AiService;
using Orange.Ams.Handles;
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
        agent.AgentTask = new AgentTask(agent); // 测试环境注入 AT（句柄中心重构后依赖）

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

        var agent = AgentBuilder.Create(options);
        agent.AgentTask = new AgentTask(agent); // 测试环境注入 AT（句柄中心重构后依赖）
        return agent;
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
        agent.AgentTask = new AgentTask(agent); // 测试环境注入 AT（句柄中心重构后依赖）
        return agent;
    }

    /// <summary>
    /// 创建测试用 Agent，加载真实 DeepSeek API 配置。
    /// 用于端到端流程测试。
    /// </summary>
    /// <remarks>
    /// AMS 根目录解析（路径边界裁定 2026-08-09，替代原 5 级上跳假设）：
    /// 1. 环境变量 <c>AMS_ROOT_DIRECTORY</c>（显式指定，推荐）；
    /// 2. 兜底：从 AppContext.BaseDirectory 向上最多跳 6 级找含 ai-services 的目录（兼容旧测试布局）。
    /// </remarks>
    public static Agent CreateWithDeepSeek(ToolRegistryModule? toolRegistry = null)
    {
        var amsRoot = Environment.GetEnvironmentVariable("AMS_ROOT_DIRECTORY");
        if (string.IsNullOrWhiteSpace(amsRoot))
        {
            amsRoot = FindAmsRootUpward(AppContext.BaseDirectory);
        }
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
        agent.AgentTask = new AgentTask(agent); // 测试环境注入 AT（句柄中心重构后依赖）
        return agent;
    }

    /// <summary>
    /// 从 start 向上查找含 ai-services 目录的 AMS 根（最多 8 级）。
    /// 替代原固定 5 级上跳（路径边界裁定 2026-08-09）：向上找实际目录，不假设固定层深。
    /// </summary>
    private static string FindAmsRootUpward(string start)
    {
        var dir = new DirectoryInfo(start);
        for (var i = 0; i < 8 && dir is not null; i++)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "ai-services")))
                return dir.FullName;
            dir = dir.Parent;
        }
        // 找不到时回退 start（AiServiceManager 会自动创建 ai-services 占位，抛"未配置"异常）
        return Path.GetFullPath(start);
    }

    /// <summary>
    /// 注册 GetCurrentTime 默认工具（测试用）。
    /// 从 DebugSystem.RegisterDefaultTool 迁移。
    /// </summary>
    public static void RegisterGetCurrentTime(ToolRegistryModule registry)
    {
        var tool = new ToolFunctionFromDelegate(
            "workspace",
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
