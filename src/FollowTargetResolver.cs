namespace Orange.Ams;

/// <summary>
/// 跟随模式决策逻辑（纯静态，可单测）。不依赖 UI/Dispatcher。
/// 规则见 docs/跟随模式/requirements.md R3/R4/R5/R7：
/// - 活跃委托 = 父 agent 的子 agent 型委托后端（按委托发起先后）满足 ChildAgentId 非空、未汇报（!HasReport）、子 agent 存活。
/// - 下钻 = 沿第一个活跃委托递归到叶子；汇报后 = 父下无其他活跃子则上浮到父，否则平移到其他第一个活跃子，再下钻。
/// </summary>
public static class FollowTargetResolver
{
    /// <summary>深度优先下钻：从 root 出发，沿第一个活跃委托递归到叶子（无活跃委托时返回 root 自身）。</summary>
    public static Agent DiveDeepest(Agent root)
    {
        var current = root;
        while (GetFirstActiveChild(current) is { } child)
            current = child;
        return current;
    }

    /// <summary>父 agent 的第一个活跃子 agent（按委托发起先后）。无则 null。</summary>
    public static Agent? GetFirstActiveChild(Agent parent)
    {
        foreach (var backend in parent.GetSubAgentBackends())
        {
            if (!IsActiveBackend(backend))
                continue;
            var child = AgentRegistry.Get(backend.ResolveChildAgentId());
            if (child is null || child.IsDestroyed)
                continue;
            return child;
        }
        return null;
    }

    /// <summary>
    /// 汇报后的重选目标（R4）：父下无其他活跃子 → 父（上浮）；有 → 其他第一个活跃子（平移）。
    /// 对结果继续深度下钻（R3 下钻规则）。
    /// </summary>
    public static Agent ResolveAfterReport(Agent parent, Guid reportedChildId)
    {
        var other = GetOtherActiveChild(parent, reportedChildId);
        return DiveDeepest(other ?? parent);
    }

    /// <summary>父 agent 中排除指定子 agent 后的第一个活跃子 agent（无则 null）。</summary>
    private static Agent? GetOtherActiveChild(Agent parent, Guid excludeChildId)
    {
        foreach (var backend in parent.GetSubAgentBackends())
        {
            if (backend.ResolveChildAgentId() == excludeChildId)
                continue;
            if (!IsActiveBackend(backend))
                continue;
            var child = AgentRegistry.Get(backend.ResolveChildAgentId());
            if (child is null || child.IsDestroyed)
                continue;
            return child;
        }
        return null;
    }

    private static bool IsActiveBackend(GrillCapableBackendModule backend)
        => backend.ResolveChildAgentId() != Guid.Empty && !backend.HasReport;
}
