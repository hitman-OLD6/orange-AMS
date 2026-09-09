namespace Orange.Ams.Tools;

using Orange.Ams.Context;
using Orange.Ams.Handles;

/// <summary>
/// 工具调用句柄（ToolExecutionSystem 内部使用）——继承句柄基类，句柄字段划分：基类=控制通道，子类=业务元数据。
/// 双层初始化（Q11）：申请方（ToolRegistryModule/ReplyParseSystem）申请未初始化句柄并填业务数据（构造不建 CTS/不注入超时）；
/// 异步流程起点方法（ToolExecutionSystem.ExecuteHandleAsync）执行时完成流程激活（Initialize 链接 ct → OnStart → 运行中）。
/// 超时配置声明来源（QB11-a）：构造时解析 function.Timeout ?? DefaultToolTimeout 存入 Timeout 属性；
/// 阶段6（2026-08-21）：超时注入上移 ToolExecutionSystem（执行时读 handle.Timeout 包装 CancelAfter），句柄不再注入超时。
/// 执行进度统一由基类 Handle.State 表达（QB6-a：ToolCallPhase 已废弃，无"已完成"可查询态）。
/// 异步操作结束后句柄立即销毁（TCS 独立承载，结果不依赖句柄存活）。
/// </summary>
public sealed class ToolCallHandle : Handle
{
    /// <summary>工具调用 ID。</summary>
    public string ToolCallId { get; }

    /// <summary>函数名（决策 88：替换 CallRecord）。</summary>
    public string FunctionName { get; }

    /// <summary>参数 JSON（决策 88：替换 CallRecord）。</summary>
    public string ArgumentsJson { get; }

    /// <summary>所属 ParseResultEntry（用于写入 ToolResultRecord）。</summary>
    public ParseResultEntry OwnerEntry { get; }

    /// <summary>超时配置声明值（QB11-a：阶段6 由 ToolExecutionSystem 执行时读取包装；Timeout.InfiniteTimeSpan 表示不设超时）。</summary>
    public TimeSpan Timeout { get; }

    /// <summary>取消令牌（从基类 CancellationSource 取值，ADR 0024）。</summary>
    public new CancellationToken CancellationToken => CancellationSource?.Token ?? default;

    /// <summary>结果 TCS（TCS 独立承载——句柄销毁后仍可 await 结果）。</summary>
    public TaskCompletionSource<ToolResult> Tcs { get; }

    /// <summary>归属 layer（从 LLM 参数提取，默认 null 自动分配）。</summary>
    public string? Layer { get; set; }

    /// <summary>错误缓冲区（执行阶段捕获的异常）。</summary>
    public Exception? CaughtException { get; set; }

    /// <summary>最终结果（TCS.SetResult 后填充）。</summary>
    public ToolResult? Result { get; set; }

    /// <summary>父级取消令牌（申请时传入，Initialize 时链接进 CancellationSource；保留请求级取消链路）。</summary>
    private readonly CancellationToken _parentToken;

    /// <summary>
    /// 归档目标 ToolRegistryModule 引用（S3）——RegisterToolCall 时注入（ToolRegistryModule 单向持有管理器引用，反向注入句柄）。
    /// Archive() 经此写入 _toolArchives（不直接访问 tool 执行，R1 归档路径）。
    /// 直接 new + manager.Register 的测试路径为 null，Archive 空安全跳过。
    /// </summary>
    internal ToolRegistryModule? ToolRegistry { get; set; }

    /// <summary>
    /// 句柄运行主体（执行它的 agent，I4）——tool 句柄无"指向 vs 生成者"之分（只属于一个 agent），沿用 Owner 名。
    /// 由 AT.CreateToolHandle 申请时注入（从父句柄指向的 agent 推导）。
    /// </summary>
    internal Agent? Owner { get; set; }

    /// <inheritdoc />
    public override Task Completion => Tcs.Task;

    /// <summary>
    /// 构造 ToolCallHandle——仅填业务数据 + 存父级 ct（双层初始化阶段 1：申请 + 数据填充），不建 CTS/不注入超时。
    /// 状态保持 Uninitialized；流程激活（Initialize/OnStart）由异步流程起点方法执行（QB7-a）。
    /// </summary>
    /// <param name="toolCallId">工具调用 ID。</param>
    /// <param name="functionName">函数名。</param>
    /// <param name="argumentsJson">参数 JSON。</param>
    /// <param name="ownerEntry">所属 ParseResultEntry。</param>
    /// <param name="timeout">超时配置声明值（Initialize 时注入，Timeout.InfiniteTimeSpan 不设超时）。</param>
    /// <param name="layer">归属 layer（可选）。</param>
    /// <param name="parentToken">父级取消令牌（可选，Initialize 时链接，保留请求级/委托级取消链路）。</param>
    public ToolCallHandle(
        string toolCallId,
        string functionName,
        string argumentsJson,
        ParseResultEntry ownerEntry,
        TimeSpan timeout,
        string? layer = null,
        CancellationToken parentToken = default)
        : base(toolCallId)
    {
        ToolCallId = toolCallId ?? throw new ArgumentNullException(nameof(toolCallId));
        FunctionName = functionName ?? throw new ArgumentNullException(nameof(functionName));
        ArgumentsJson = argumentsJson ?? throw new ArgumentNullException(nameof(argumentsJson));
        OwnerEntry = ownerEntry ?? throw new ArgumentNullException(nameof(ownerEntry));
        Timeout = timeout;
        Layer = layer;
        _parentToken = parentToken;
        Tcs = new TaskCompletionSource<ToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>
    /// 初始化（双层初始化阶段 2 覆写）——链接父 ct（优先申请时传入的 parentToken）。
    /// 阶段6（2026-08-21）：不再注入超时（超时由 ToolExecutionSystem 执行时包装）。
    /// </summary>
    public override void Initialize(CancellationToken parentToken = default)
    {
        var effectiveParent = _parentToken.CanBeCanceled ? _parentToken : parentToken;
        base.Initialize(effectiveParent);
    }

    /// <summary>
    /// 完成销毁（Handle 完成时调用，ADR 0024 + 句柄完成即销毁）。幂等。
    /// 委托基类 DisposeInternal（注销 + 释放 ct）；TCS 独立承载，结果不依赖句柄存活。
    /// 注销保证管理器只持有存活句柄（R1 验收）。
    /// </summary>
    public void FinalizeAndDispose()
    {
        // 句柄完成即销毁：统一走基类销毁（注销 + 释放 ct）
        DisposeInternal();
    }

}
