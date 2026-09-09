using System.Text.Json;

namespace Orange.Ams.Tools;

/// <summary>
/// 工具读档恢复策略（ADR 0027）。
/// Normal（默认）：读档时调 RestorePendingAsync 重建 Handle 走 ToolExecutionSystem 正常路径重新执行。
/// Delegation：委托工具（SubmitDelegation）标记此策略，不调 RestorePendingAsync，
///   而是调 DelegationHandlerSystem.RestoreDelegationAsync（读档子 Agent + 继续工作周期）。
/// </summary>
public enum RestoreStrategy
{
    /// <summary>普通工具--重建 Handle 重新执行 InvokeAsync。</summary>
    Normal,
    /// <summary>委托工具--走 RestoreDelegationAsync 读档子 Agent 恢复。</summary>
    Delegation
}

/// <summary>
/// 工具函数抽象基类。
/// </summary>
public abstract class ToolFunction
{
    /// <summary>所属包名（工具包声明，Q1 修订：全名 = 包名_toolID，下划线分隔，符合 LLM API function.name 模式 ^[a-zA-Z0-9_-]+$）。</summary>
    public string Package { get; }

    /// <summary>工具 ID（包内标识，命名风格自由）。</summary>
    public string ToolId { get; }

    /// <summary>工具全局唯一名（注册表 key）= `{Package}_{ToolId}`。</summary>
    public string Name { get; }

    /// <summary>函数描述。</summary>
    public string Description { get; }

    /// <summary>参数列表。</summary>
    public IReadOnlyList<ToolParameter> Parameters { get; }

    /// <summary>返回值的 .NET 类型。</summary>
    public Type ReturnType { get; }

    /// <summary>完整 OpenAI function schema JSON（构造时由 ToolSchemaBuilder 生成）。子类可覆写以提供自定义 schema。</summary>
    public virtual JsonElement FunctionSchema { get; protected set; }

    /// <summary>工具超时（null = 使用 ConfigModule 全局默认，ADR 0024）。</summary>
    public TimeSpan? Timeout { get; }

    /// <summary>是否使用委托默认超时（true 时超时读 ConfigModule.DefaultDelegationTimeout）。</summary>
    public bool UseDelegationTimeout { get; }

    /// <summary>读档恢复策略（ADR 0027，默认 Normal）。</summary>
    public RestoreStrategy RestoreStrategy { get; }

    /// <summary>
    /// 历史调用记录保留个数（0 = 不限制）。
    /// 大于 0 时，上下文构建中该工具在对话历史里的调用记录按滚动窗口保留最近 N 次，
    /// 超出部分的最旧调用（call + result 成对）在上下文视图中被屏蔽，原始记录保留供读档恢复。
    /// </summary>
    public int HistoryRetentionCount { get; }

    protected ToolFunction(
        string package,
        string toolId,
        string description,
        IReadOnlyList<ToolParameter> parameters,
        Type returnType,
        TimeSpan? timeout = null,
        RestoreStrategy restoreStrategy = RestoreStrategy.Normal,
        bool useDelegationTimeout = false,
        int historyRetentionCount = 0)
    {
        if (string.IsNullOrWhiteSpace(package))
            throw new ArgumentException("包名不能为空", nameof(package));
        // 分隔符为 '_'（LLM API function.name 模式 ^[a-zA-Z0-9_-]+$ 不允许 '.'）：包名禁止含 '_'，保证切分无歧义
        if (package.Contains('_'))
            throw new ArgumentException($"包名不能包含 '_'（全名 = 包名_toolID，下划线为分隔符）: {package}", nameof(package));
        if (string.IsNullOrWhiteSpace(toolId))
            throw new ArgumentException("工具 ID 不能为空", nameof(toolId));
        Package = package;
        ToolId = toolId;
        Name = $"{package}_{toolId}";
        Description = description ?? throw new ArgumentNullException(nameof(description));
        Parameters = parameters ?? throw new ArgumentNullException(nameof(parameters));
        ReturnType = returnType ?? throw new ArgumentNullException(nameof(returnType));
        Timeout = timeout;
        RestoreStrategy = restoreStrategy;
        UseDelegationTimeout = useDelegationTimeout;
        HistoryRetentionCount = historyRetentionCount;

        // 为每个参数推导 schema
        foreach (var param in parameters)
        {
            param.JsonSchema = ToolSchemaBuilder.BuildParameterSchema(param);
        }
        // 组装函数级 schema
        FunctionSchema = ToolSchemaBuilder.BuildFunctionSchema(this);
    }

    /// <summary>执行工具。子类覆写。</summary>
    public abstract Task<ToolResult> InvokeAsync(ToolCallContext context, CancellationToken cancellationToken);

    /// <summary>创建副本，替换参数列表。子类实现拷贝逻辑（保留调用逻辑，替换参数）。</summary>
    public abstract ToolFunction WithParameters(ToolParameter[] parameters);

    /// <summary>重新生成 FunctionSchema（WithParameters 后调用）。</summary>
    protected void RegenerateSchema()
    {
        FunctionSchema = ToolSchemaBuilder.BuildFunctionSchema(this);
    }

    /// <summary>
    /// 读档恢复 pending 工具调用（ADR 0027 虚方法，默认实现）。
    /// 用 ToolCallRecord 重建 ToolCallHandle（新建 TCS/CTS，OwnerEntry 指向已反序列化的 ParseResultEntry）
    /// -> 注册到 layer（LayerId 从阻塞执行表取）-> 走 ToolExecutionSystem.ExecuteLayer 正常路径重新执行 InvokeAsync。
    /// 工具执行经 ToolExecutionSystem.ExecuteLayer（fire-and-forget），完成唤醒由句柄等待步骤承担。
    /// 委托工具（RestoreStrategy=Delegation）不调此方法--由 AgentHandle.Restore() 的旧存档回退路径跳过，委托恢复统一经后端模块处理。
    /// </summary>
    /// <param name="call">存档中的工具调用记录（含 ToolCallId/FunctionName/ArgumentsJson）。</param>
    /// <param name="ownerEntry">已反序列化的归属 ParseResultEntry（pending ToolResultRecord 已存在，执行后更新为 final）。</param>
    /// <param name="agent">读档重建的 Agent。</param>
    /// <param name="layerId">从阻塞执行表取的 layerId（pending 工具所属 layer）。</param>
    /// <param name="ct">取消令牌。</param>
    public virtual Task RestorePendingAsync(
        Orange.Ams.Context.Records.ToolCallRecord call,
        Orange.Ams.Context.ParseResultEntry ownerEntry,
        Agent agent,
        string layerId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(ownerEntry);
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(layerId);

        // 超时：委托类工具读 DefaultDelegationTimeout，普通工具读 Timeout ?? DefaultToolTimeout
        var timeout = UseDelegationTimeout
            ? agent.Config!.DefaultDelegationTimeout
            : Timeout ?? agent.Config!.DefaultToolTimeout;

        // 经 AT 申请未初始化 ToolCallHandle（申请即注册，父句柄 = agent.MainHandle）
        var (handle, _) = agent.AgentTask!.CreateToolHandle(
            agent.MainHandle!,
            call.ToolCallId,
            call.FunctionName,
            call.ArgumentsJson,
            ownerEntry,
            timeout,
            layerId,
            ct);

        // 注册到 layer（递增 TotalCount）
        agent.ToolRegistry!.RegisterToolCall(layerId, handle);

        // 走 ToolExecutionSystem.ExecuteLayer 正常路径重新执行（fire-and-forget）
        agent.ToolRegistry.ExecutionSystem?.ExecuteLayer(layerId, agent);

        return Task.CompletedTask;
    }
}
