using System.Text;

using Orange.Ams.Context;
using Orange.Ams.Handles;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 汇报提取模块--超时保护的核心模块。
/// 子 Agent 创建时预注册（休眠态），超时触发时激活。
/// 休眠态不影响子 Agent 正常运行；激活后没收所有工具（除 SubmitReport）+ 注入超时提示 + 取消当前 LLM 请求。
/// 实现 IToolVisibilityContributor（黑名单）+ IContextContributor（超时提示）+ IRequestCancellationTokenContributor（请求级 CT）。
/// 状态不持久化，读档后重置为休眠态。
/// </summary>
[ContextContributor(122)]
public sealed class ReportExtractionModule : ModuleBase, IContextContributor, IToolVisibilityContributor, IRequestCancellationTokenContributor
{
    private readonly Lock _stateLock = new();
    private bool _isConfiscated;
    private bool _isInGracePeriod;
    private HashSet<string> _excludedTools = new();
    private CancellationTokenSource _requestCts = new();
    private Timer? _gracePeriodTimer;

    /// <summary>宽限期时长（5 分钟）。非 readonly——测试可通过反射注入短宽限期（宽限期 Timer 需在测试内触发）。</summary>
    public static TimeSpan GracePeriod = TimeSpan.FromMinutes(5);

    /// <summary>宽限期到期强制构造的超时汇报 JSON。</summary>
    public const string TimeoutReportJson =
        """{"error":"委托超时","summary":"宽限期(5分钟)内未提交汇报，强制构造超时汇报"}""";

    /// <summary>是否处于宽限期（没收激活后、宽限期到期前）。阶段6 迁入本模块（QI34=a），供 ParseStep 空回复计数抑制读取。</summary>
    public bool IsInGracePeriod
    {
        get { lock (_stateLock) return _isInGracePeriod; }
    }

    /// <summary>
    /// 激活没收--超时 Timer 触发时调用。
    /// 设 _isConfiscated=true，捕获黑名单，Cancel 当前请求 CTS 打破 in-flight LLM 请求，注入超时提示。
    /// 幂等：重复调用无副作用。
    /// </summary>
    public void Activate()
    {
        CancellationTokenSource? oldCts = null;
        lock (_stateLock)
        {
            if (_isConfiscated) return;
            _isConfiscated = true;

            // 捕获全部注册工具名 - {SubmitReport} 作为黑名单
            _excludedTools = new HashSet<string>(
                Owner?.ToolRegistry?.GetAllToolsFromAllProviders()?.Select(t => t.Name) ?? Enumerable.Empty<string>(),
                StringComparer.Ordinal);
            _excludedTools.Remove("delegation_SubmitReport");
            // ADR 0041：工具没收为合法失效事件，工具表缓存需重建（否则黑名单不生效）
            Owner?.ToolRegistry?.RegistrySystem?.InvalidateVisibleToolsCache();

            // Cancel 当前请求 CTS 打破 in-flight LLM 请求 pending 死锁
            oldCts = _requestCts;
            _requestCts = new CancellationTokenSource();
        }
        oldCts?.Cancel();
        oldCts?.Dispose();

        // 注入超时提示（best-effort，agent 繁忙时被拒绝，Build() 会补上）
        TryInjectSignal(BuildTimeoutPrompt());
    }

    /// <summary>
    /// 启动宽限期（阶段6，QI34=a）——委托超时没收后由 AgentFlowModule 调用。
    /// 设 IsInGracePeriod + 启动宽限期 Timer。到期时若子 agent 仍未汇报，记录超时汇报 + 经句柄 SetReport 递交 + Cancel LinkedCts（R6/R7）。
    /// </summary>
    public void StartGracePeriod()
    {
        lock (_stateLock)
        {
            if (!_isConfiscated)
                return; // 未没收不启动宽限期
            _isInGracePeriod = true;
            _gracePeriodTimer?.Dispose();
            _gracePeriodTimer = new Timer(
                _ => OnGracePeriodElapsed(), null, GracePeriod, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>
    /// 宽限期到期回调（线程池线程）——幂等检查 HasReport 后记录超时汇报 + 经句柄递交 + 取消 LinkedCts 使流程退出。
    /// 超时汇报死锁修复（R6/R7，2026-08-26）：
    /// - R6：不 WriteReport（不设子 agent HasReport），改 RecordReportToParent 写父侧元数据——保持"未提交汇报"状态，
    ///   归档判定为 RuntimeInterrupted（可恢复），读档续跑而非直接收尾。
    /// - R7：Cancel LinkedCts 使子 agent 流程退出（ExecuteAsync 的 await childRunTask 抛 OCE → catch 分支归档）。
    ///   修订阶段6 Q32=a「不显式 ct 硬取消，句柄销毁自然收敛」——因 DisposeInternal 只 Dispose 不 Cancel，自然收敛失效。
    /// </summary>
    private void OnGracePeriodElapsed()
    {
        var delegation = Owner?.GetModule<DelegationModule>();
        if (delegation is null || delegation.HasReport)
            return; // 幂等：已有汇报（宽限期内自主 SubmitReport）→ 正常完成，不强制中止

        // R6：记录超时 Failure 到父侧元数据（供父 agent LLM 注入），不设子 agent HasReport
        delegation.RecordReportToParent("Failure", TimeoutReportJson);
        // 级联取消子委托（孙 agent）：超时退出前先让子委托收敛，否则句柄销毁时"先子后父"不变量被破坏
        CancelChildDelegations();
        // 兜底递交：经句柄直接递交，委托者必然在「超时 + 宽限期」后收到汇报信号（R2 语义迁入，TrySetResult 幂等）。
        // 用 CompleteReportWithoutDispose（只完成 TCS、不销毁句柄）——超时兜底时子 agent 可能仍有未销毁的
        // agent 子句柄（孙委托未收敛），SetReport 的"完成即销毁"会破坏"先子后父"不变量而抛异常崩溃。
        // 句柄销毁交由 Cancel LinkedCts → 流程退出 → RunAsync finally 的 DisposeInternal 自然完成。
        (Owner?.MainHandle as AgentHandle)?.CompleteReportWithoutDispose(new Report("Failure", TimeoutReportJson));
        // R7：取消 LinkedCts 使子 agent 流程退出（ExecuteAsync catch 分支归档 RuntimeInterrupted，可恢复续跑）
        delegation.LinkedCts.Cancel();
    }

    /// <summary>级联取消本 agent 的所有 agent 子句柄委托（孙 agent 委托服务 Abort），使子委托先于自身收敛。</summary>
    private void CancelChildDelegations()
    {
        var mainHandle = Owner?.MainHandle;
        var task = Owner?.AgentTask;
        if (mainHandle is null || task is null)
            return;

        foreach (var child in task.Handles.GetChildren<AgentHandle>(mainHandle))
        {
            try
            {
                child.BackendSystem?.Abort();
            }
            catch
            {
                // 子委托可能已结束/已销毁，吞没
            }
        }
    }

    // ===== IToolVisibilityContributor =====

    public IReadOnlyCollection<string> GetVisibleTools() => Array.Empty<string>();

    public IReadOnlyCollection<string> GetExcludedTools()
    {
        lock (_stateLock) return _isConfiscated ? _excludedTools : Array.Empty<string>();
    }

    // ===== IContextContributor =====

    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        lock (_stateLock)
        {
            if (!_isConfiscated) return operations;
        }

        var buildId = Guid.NewGuid().ToString();
        var sb = new StringBuilder();
        sb.AppendLine("[超时通知] 委托已超时。");
        sb.AppendLine("除 SubmitReport 外所有工具已被禁用。");
        sb.AppendLine();
        sb.AppendLine("你必须立即调用 SubmitReport 提交汇报。");
        sb.AppendLine();
        sb.AppendLine("汇报要求：");
        sb.AppendLine("- 根据你的委托类型选择合适的汇报类型（如 success/failed/impossible/capability_gap）");
        sb.AppendLine("- 若未能完成任务，在汇报中包含已完成的进度和未完成的原因");
        sb.AppendLine("- 这些信息对决策者至关重要--不要留空或敷衍填写");

        var fragment = new Fragment(buildId + "#f0", sb.ToString());
        var message = new Message(buildId + "#extract", AuthorRole.User, new[] { fragment });
        message.Tags.Add("timeout-extraction");
        message.Owner = this;
        var entry = new SingleMessageEntry(buildId + "#extract-entry", message);
        operations.Add(new InjectOperation("goal", entry));
        return operations;
    }

    // ===== IRequestCancellationTokenContributor =====

    /// <summary>
    /// 获取当前请求级 CancellationToken。休眠态也返回可取消 CT（被 RunFlowSystem 链入）。
    /// 激活时旧 CTS 被 Cancel，中断 in-flight LLM 请求。
    /// </summary>
    public CancellationToken RequestCancellationToken
    {
        get
        {
            lock (_stateLock) return _requestCts.Token;
        }
    }

    // ===== 内部方法 =====

    private void TryInjectSignal(string content)
    {
        // R5 修复（超时汇报死锁修复）：改用系统注入通道 SubmitSystemInput——
        // 子 agent 忙碌（in-flight 请求）时暂存到 _pendingSystemInput，回 WaitInputStep 冲洗，不丢信号。
        // 与 grill 提问/审查请求/nag 注入同通道；SubmitUserInput 在忙碌时早退丢弃。
        try { Owner?.AgentFlow?.SubmitSystemInput(content); }
        catch { /* Agent 已销毁或繁忙，吞没 */ }
    }

    private static string BuildTimeoutPrompt()
    {
        var sb = new StringBuilder();
        sb.AppendLine("[超时通知] 委托已超时。");
        sb.AppendLine("除 SubmitReport 外所有工具已被禁用。");
        sb.AppendLine();
        sb.AppendLine("你必须立即调用 SubmitReport 提交汇报。");
        sb.AppendLine("在汇报中包含已完成的进度和未完成的原因。");
        return sb.ToString();
    }

    // ===== 生命周期 =====

    protected internal override void OnDestroy()
    {
        lock (_stateLock)
        {
            _gracePeriodTimer?.Dispose();
            _gracePeriodTimer = null;
            _isInGracePeriod = false;
            _requestCts.Dispose();
        }
    }

    // ===== 归档（状态不持久化，读档后重置）=====

    protected override void ReadArchive(ArchiveReader reader)
    {
        // 不读取归档数据，重置为休眠态
        lock (_stateLock)
        {
            _isConfiscated = false;
            _isInGracePeriod = false;
            _gracePeriodTimer?.Dispose();
            _gracePeriodTimer = null;
            _excludedTools = new();
            _requestCts?.Dispose();
            _requestCts = new CancellationTokenSource();
        }
    }

    // ===== 预注册装配（阶段6 迁入，原 DelegationTimeoutProtection.EnsureReportExtractionModule）=====

    /// <summary>
    /// 确保子 Agent 上有且仅有一个休眠态 ReportExtractionModule。
    /// 若已存在（可能是从上次运行残留的已激活模块或读档恢复的模块），移除后新建。
    /// 由 AgentFlowModule 委托超时自持启动时调用（R1 预注册：模块须在首轮 LLM 请求前被
    /// IRequestCancellationTokenContributor 收集，超时没收激活时 Cancel 才能打断 in-flight 请求）。
    /// </summary>
    public static ReportExtractionModule EnsureReportExtractionModule(Agent childAgent)
    {
        ArgumentNullException.ThrowIfNull(childAgent);

        var existing = childAgent.GetModule<ReportExtractionModule>();
        if (existing is not null)
        {
            childAgent.RemoveModule(existing);
            childAgent.ContextManager!.UnregisterContributor(existing);
            childAgent.ToolRegistry!.UnregisterVisibilityContributor(existing);
        }

        var extractionModule = new ReportExtractionModule();
        extractionModule.Register(childAgent);
        childAgent.ContextManager!.RegisterContributor(extractionModule);
        childAgent.ToolRegistry!.RegisterVisibilityContributor(extractionModule);
        return extractionModule;
    }
}
