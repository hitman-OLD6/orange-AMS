namespace Orange.Ams;

using Orange.Ams.Handles;
using Orange.Ams.Serialization;

/// <summary>
/// Agent 生成参数类--聚合 10 个核心/框架模块，构造时校验非空。
/// 核心模块（6个）：Config/Role/Instruction/ContextManager/Conversation/AgentFlow
/// 框架模块（4个）：AiService/ToolRegistry/DelegationHandler/Archive
/// AgentFlow 排最后，确保其 CreateSystems 时其他模块的 System 都已创建。
/// （HandleManagerModule 已删除——句柄管理迁移到 AgentTask，I7）
/// </summary>
public sealed class AgentOptions
{
    /// <summary>配置模块（核心）。</summary>
    public ConfigModule Config { get; }

    /// <summary>角色模块（核心）。</summary>
    public RoleModule Role { get; }

    /// <summary>指令模块（核心）。</summary>
    public InstructionModule Instruction { get; }

    /// <summary>上下文管理模块（核心）。</summary>
    public ContextManagerModule ContextManager { get; }

    /// <summary>对话历史模块（核心）。</summary>
    public ConversationModule Conversation { get; }

    /// <summary>AI 服务模块（框架）。</summary>
    public AiServiceModule AiService { get; }

    /// <summary>工具注册模块（框架）。</summary>
    public ToolRegistryModule ToolRegistry { get; }

    /// <summary>委托处理模块（框架，D13：必填，无委托能力的 Agent 也持有）。</summary>
    public DelegationHandlerModule DelegationHandler { get; }

    /// <summary>归档模块（框架，ADR 0025：必填，持 IArchiveStore）。</summary>
    public ArchiveModule Archive { get; }

    /// <summary>Agent 流程模块（核心，最后注册）。</summary>
    public AgentFlowModule AgentFlow { get; }

    /// <summary>
    /// 构造 AgentOptions，10 个核心/框架模块均为必填，任一为 null 抛异常。
    /// </summary>
    public AgentOptions(
        ConfigModule config,
        RoleModule role,
        InstructionModule instruction,
        ContextManagerModule contextManager,
        ConversationModule conversation,
        AiServiceModule aiService,
        ToolRegistryModule toolRegistry,
        DelegationHandlerModule delegationHandler,
        ArchiveModule archive,
        AgentFlowModule agentFlow)
    {
        Config = config ?? throw new ArgumentNullException(nameof(config));
        Role = role ?? throw new ArgumentNullException(nameof(role));
        Instruction = instruction ?? throw new ArgumentNullException(nameof(instruction));
        ContextManager = contextManager ?? throw new ArgumentNullException(nameof(contextManager));
        Conversation = conversation ?? throw new ArgumentNullException(nameof(conversation));
        AiService = aiService ?? throw new ArgumentNullException(nameof(aiService));
        ToolRegistry = toolRegistry ?? throw new ArgumentNullException(nameof(toolRegistry));
        DelegationHandler = delegationHandler ?? throw new ArgumentNullException(nameof(delegationHandler));
        Archive = archive ?? throw new ArgumentNullException(nameof(archive));
        AgentFlow = agentFlow ?? throw new ArgumentNullException(nameof(agentFlow));
    }
}
