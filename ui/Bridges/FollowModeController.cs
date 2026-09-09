using Avalonia.Threading;

using Orange.Ams;
using Orange.Ams.UI.ViewModels;

namespace Orange.Ams.UI.Bridges;

/// <summary>
/// 跟随模式控制器（薄壳）：订阅内核委托生命周期事件，经 Dispatcher 投递到 UI 线程，
/// 通过树 VM 选中链路（ExpandPathTo + SelectNode）驱动界面——触发 SelectedNodeChanged
/// → 主 VM OnSelectedNodeChanged → SelectAgent → HistoryLoadedSignal 刷新对话历史。
/// 决策逻辑在 <see cref="FollowTargetResolver"/>（纯静态可单测）。
/// </summary>
public sealed class FollowModeController : IDisposable
{
    private readonly AgentTreeViewModel _agentTree;
    private readonly Agent _mainAgent;
    private bool _isEnabled;
    private bool _disposed;

    public FollowModeController(AgentTreeViewModel agentTree, Agent mainAgent)
    {
        _agentTree = agentTree;
        _mainAgent = mainAgent;
        DelegationEvents.DelegationStarted += OnDelegationStarted;
        DelegationEvents.ReportSubmitted += OnReportSubmitted;
    }

    /// <summary>当前是否启用跟随。</summary>
    public bool IsEnabled => _isEnabled;

    /// <summary>启用/停用跟随。启用时立即聚焦当前活跃委托链（R7）。</summary>
    public void SetEnabled(bool enabled)
    {
        _isEnabled = enabled;
        if (enabled)
            ExecuteOnUi(() => Select(FollowTargetResolver.DiveDeepest(_mainAgent)));
    }

    /// <summary>委托发起（R3）：选中刚就绪的子 agent 并递归下钻。R9/S8：限定当前 AT（后台 AT 委托事件不跳转）。</summary>
    private void OnDelegationStarted(Guid parentAgentId, Guid childAgentId)
    {
        if (!_isEnabled || _disposed)
            return;
        var child = AgentRegistry.Get(childAgentId);
        if (child is null || child.IsDestroyed)
            return;
        if (!IsOwnAt(child))
            return;
        ExecuteOnUi(() => Select(FollowTargetResolver.DiveDeepest(child)));
    }

    /// <summary>汇报提交（R4）：基于汇报的子 agent 的父重选（上浮/平移）再下钻。R9/S8：限定当前 AT。</summary>
    private void OnReportSubmitted(Guid parentAgentId, Guid childAgentId)
    {
        if (!_isEnabled || _disposed)
            return;
        var parent = AgentRegistry.Get(parentAgentId);
        if (parent is null)
            return;
        if (!IsOwnAt(parent))
            return;
        ExecuteOnUi(() => Select(FollowTargetResolver.ResolveAfterReport(parent, childAgentId)));
    }

    /// <summary>判定 agent 是否属于本控制器的 AT（其 AT 主 agent 为当前绑定主 agent）。</summary>
    private bool IsOwnAt(Agent agent)
        => agent.AgentTask?.MainAgent?.Id == _mainAgent.Id;

    /// <summary>树选中链路：展开祖先链 + 选中节点（触发完整选中链路）。</summary>
    private void Select(Agent target)
    {
        _agentTree.ExpandPathTo(target.Id);
        _agentTree.SelectNode(target.Id);
    }

    private static void ExecuteOnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        DelegationEvents.DelegationStarted -= OnDelegationStarted;
        DelegationEvents.ReportSubmitted -= OnReportSubmitted;
    }
}
