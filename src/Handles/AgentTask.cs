using Orange.Ams.Context;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;
using Orange.Ams.Tools;

namespace Orange.Ams.Handles;

/// <summary>
/// agent 任务（Agent Task，AT）——一个主 agent 及其生成的其他运行时对象的集合，作为运行时级的句柄管理中心。
/// 持主 agent 句柄（根键）+ 其派生的全部句柄（句柄树字典），集中管理句柄申请。
/// 当前默认一个运行时一个任务；后续允许一个运行时多任务（故 AT 非全局静态，由 app 层创建、沿 agent 树注入）。
/// AT 下辖"归档管理器"（ArchiveManager）统一持久化句柄元数据 + 全局停止编排（PrestopAll/StopAll）+ 归档入口（TriggerGlobalArchive/TriggerSingleArchive）。
/// </summary>
public sealed class AgentTask
{
    /// <summary>主 agent（本任务的根 agent）。</summary>
    public Agent MainAgent { get; }

    /// <summary>主 agent 句柄（根键）——AT 以额外字段直接锚定（根键无父、只出现在字典键位）。</summary>
    public AgentHandle RootHandle { get; }

    /// <summary>句柄树字典（父句柄 → 子句柄列表，集中管理整棵树）。</summary>
    private readonly HandleTreeDictionary _handles = new();

    /// <summary>
    /// 归档管理器（AT 持有/下辖）——句柄元数据的引用 + 文件/数据持久化（I6 裁定）。
    /// 持 Store 引用 + 句柄元数据内存字典（与句柄树字典同构）。元数据持久化（文件/数据 + 引用）由本管理器负责。
    /// </summary>
    public ArchiveManager ArchiveManager { get; }

    /// <summary>创建 AT，并创建根句柄（注册进句柄树字典作根键）。生成逻辑与现状桥接层一致。</summary>
    public AgentTask(Agent mainAgent)
    {
        MainAgent = mainAgent ?? throw new ArgumentNullException(nameof(mainAgent));
        RootHandle = new AgentHandle("root-agent");
        RootHandle.SetTargetAgent(mainAgent);
        _handles.SetRoot(RootHandle);
        mainAgent.MainHandle = RootHandle;
        ArchiveManager = new ArchiveManager(mainAgent.Archive?.Store
            ?? throw new InvalidOperationException("主 agent 缺少 ArchiveModule 存储（无法初始化归档管理器）"));
    }

    /// <summary>句柄树字典（只读访问，供诊断/后续编排）。</summary>
    internal HandleTreeDictionary Handles => _handles;

    // ═══════════════════════════════════════════
    //  申请 API（申请即注册——句柄一出生就挂进句柄树字典）
    // ═══════════════════════════════════════════

    /// <summary>通用注册：把句柄挂到父句柄下（申请即注册的核心），并注入 AT 引用（句柄自注销用）。</summary>
    private void Register(Handle parent, Handle handle)
    {
        _handles.Add(parent, handle);
        handle.Manager = this;
    }

    /// <summary>
    /// 申请 tool 句柄（申请即注册）：tool 句柄挂到父句柄（执行它的 agent 的主句柄）下，tool 是叶子。
    /// tool 的 Owner（执行它的 agent）从父句柄指向的 agent 推导。
    /// layer 分组仍归 ToolRegistryModule.RegisterToolCall（不再含注册进管理器）。
    /// </summary>
    internal (ToolCallHandle Handle, Task<ToolResult> ResultTask) CreateToolHandle(
        Handle parent,
        string toolCallId,
        string functionName,
        string argumentsJson,
        ParseResultEntry ownerEntry,
        TimeSpan timeout,
        string? layer = null,
        CancellationToken parentToken = default)
    {
        ArgumentNullException.ThrowIfNull(parent);

        var handle = new ToolCallHandle(toolCallId, functionName, argumentsJson, ownerEntry, timeout, layer, parentToken);
        handle.Owner = (parent as AgentHandle)?.TargetAgent; // tool 执行它的 agent = 父句柄指向的 agent
        Register(parent, handle);
        return (handle, handle.Tcs.Task);
    }

    /// <summary>申请 agent 句柄（申请即注册）：委托句柄挂到父句柄（发起 agent 的主句柄）下。</summary>
    internal AgentHandle CreateAgentHandle(Handle parent, string delegationId, IDelegationService? backendSystem = null)
    {
        ArgumentNullException.ThrowIfNull(parent);

        var handle = new AgentHandle(delegationId, backendSystem);
        Register(parent, handle);
        return handle;
    }

    /// <summary>申请临时 agent 句柄（申请即注册）：挂到创建者（子 agent）的主句柄下。</summary>
    internal TempAgentHandle CreateTempAgentHandle(
        Handle parent, Guid tempAgentId, TempAgentCloneKind cloneKind)
    {
        ArgumentNullException.ThrowIfNull(parent);

        var handle = new TempAgentHandle(tempAgentId, cloneKind);
        Register(parent, handle);
        return handle;
    }

    // ═══════════════════════════════════════════
    //  句柄自注销（句柄销毁 → AT 反查父 → 从句柄树字典移除）
    // ═══════════════════════════════════════════

    /// <summary>移除句柄（句柄 DisposeInternal 时经 Manager 引用回调）。幂等语义由句柄树字典保证。</summary>
    internal void RemoveHandle(Handle handle)
    {
        _handles.Remove(handle);
    }

    // ═══════════════════════════════════════════
    //  全局停止编排（I4-a：先子后父 DFS，仅 agent 句柄）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 全局 prestop（异步无损失版）——沿句柄树字典 DFS 先子后父，仅 agent 句柄；
    /// 兄弟子句柄 <see cref="Task.WhenAll(IEnumerable{Task})"/> 并发；逐 agent 调流程模块 prestop 门户（完成当前步骤后再 stop）。
    /// </summary>
    public Task PrestopAll()
        => PrestopRecursiveAsync(RootHandle);

    private async Task PrestopRecursiveAsync(AgentHandle handle)
    {
        var children = _handles.GetChildren<AgentHandle>(handle);
        if (children.Count > 0)
            await Task.WhenAll(children.Select(PrestopRecursiveAsync)).ConfigureAwait(false);
        if (handle.TargetAgent is { } agent)
            await agent.AgentFlow!.PrestopCurrentStepAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 全局 stop（同步有损失版）——同上先子后父 DFS，仅 agent 句柄；兄弟子句柄串行。
    /// </summary>
    public void StopAll()
        => StopRecursive(RootHandle);

    private void StopRecursive(AgentHandle handle)
    {
        foreach (var child in _handles.GetChildren<AgentHandle>(handle))
            StopRecursive(child);
        handle.TargetAgent?.AgentFlow?.StopCurrentStep();
    }

    // ═══════════════════════════════════════════
    //  归档入口（I2-a 方法名专名化，供归档调用链发起）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 全局归档入口（TriggerGlobalArchive）——沿句柄树递归，逐 agent 经句柄 <see cref="Handle.Archive(ArchiveWriter)"/> 转发到流程归档入口。
    /// </summary>
    public void TriggerGlobalArchive(ArchiveWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArchiveRecursive(RootHandle, writer);
    }

    /// <summary>
    /// 单 agent 归档入口（TriggerSingleArchive）——经指定 agent 句柄 <see cref="Handle.Archive(ArchiveWriter)"/> 转发到流程归档入口。
    /// </summary>
    public void TriggerSingleArchive(AgentHandle handle, ArchiveWriter writer)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(writer);
        handle.Archive(writer);
    }

    private void ArchiveRecursive(AgentHandle handle, ArchiveWriter writer)
    {
        handle.Archive(writer);
        foreach (var child in _handles.GetChildren<AgentHandle>(handle))
            ArchiveRecursive(child, writer);
    }

    // ═══════════════════════════════════════════
    //  主 agent 运行托管（I11：生成逻辑不动，仅迁入 AT 方法）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 托管主 agent 运行：根句柄 Initialize（链接宿主 ct）→ RunFlowSystem.RunAsync 主循环。
    /// 生成逻辑与现状桥接层 Start 一致（root-agent 句柄 + Initialize + RunAsync），仅迁入 AT 一处。
    /// </summary>
    public Task RunAsync(CancellationToken ct)
    {
        RootHandle.Initialize(ct);
        return MainAgent.AgentFlow!.RunAsync(RootHandle);
    }
}
