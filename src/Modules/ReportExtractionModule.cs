using System.Text;

using Orange.Ams.Context;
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
    private HashSet<string> _excludedTools = new();
    private CancellationTokenSource _requestCts = new();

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
            _excludedTools.Remove("ams_SubmitReport");

            // Cancel 当前请求 CTS 打破 in-flight LLM 请求 pending 死锁
            oldCts = _requestCts;
            _requestCts = new CancellationTokenSource();
        }
        oldCts?.Cancel();
        oldCts?.Dispose();

        // 注入超时提示（best-effort，agent 繁忙时被拒绝，Build() 会补上）
        TryInjectSignal(BuildTimeoutPrompt());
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
        try { Owner?.AgentFlow?.SubmitUserInput(content); }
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
        _requestCts.Dispose();
    }

    // ===== 归档（状态不持久化，读档后重置）=====

    protected override void ReadArchive(ArchiveReader reader)
    {
        // 不读取归档数据，重置为休眠态
        lock (_stateLock)
        {
            _isConfiscated = false;
            _excludedTools = new();
            _requestCts?.Dispose();
            _requestCts = new CancellationTokenSource();
        }
    }
}
