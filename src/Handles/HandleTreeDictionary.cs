using System.Collections.Concurrent;

namespace Orange.Ams.Handles;

/// <summary>
/// 句柄树字典（Handle Tree Dictionary）——AT 内集中管理句柄的自定义字典包装。
/// 结构 dict&lt;句柄, List&lt;句柄&gt;&gt;：键 = 父句柄引用，值 = 其子句柄列表。
/// 一个句柄可同时作为键（自身有子句柄）与出现在值中（是某父句柄的子）。
/// 主 agent 句柄为根键——根键无父、只出现在键位，由 AT 经 <see cref="SetRoot"/> 锚定（额外字段持有）。
/// 删除唯一入口 = <see cref="RemoveChild"/>（从父句柄处删除子句柄）。
///
/// [并发] 句柄注册（工具/委托编排线程）与注销（各完成回调）、UI 树枚举（ComputeCanStop/ResolveStopTargetHandle）
/// 跨线程并发访问，经单一私锁 <see cref="_gate"/> 串行化全部公共成员（2026-08-17 修复）。
/// 操作频率低（句柄申请/销毁/树快照），锁开销可忽略；优于 ConcurrentDictionary 的是可保
/// RemoveChild 复合操作（后代检测 + 父列表注销 + 键/反向索引清理）原子性与严格单父语义。
/// 归档元数据字典（dict&lt;父句柄Id, List&lt;子 agent 元数据&gt;&gt;）由 AT 的 ArchiveManager 同构承载（I6 裁定）。
/// </summary>
public sealed class HandleTreeDictionary
{
    /// <summary>并发门闩：全部公共成员经此锁串行化（注册/注销/枚举跨线程并发）。</summary>
    private readonly object _gate = new();

    /// <summary>父句柄 → 子句柄列表（正向）。</summary>
    private readonly Dictionary<Handle, List<Handle>> _children = new();

    /// <summary>子句柄 → 父句柄（反向索引，句柄自注销反查父用）。</summary>
    private readonly Dictionary<Handle, Handle> _parentOf = new();

    /// <summary>整棵树全部句柄（含根句柄，供 Count/AllHandles 扁平枚举）。</summary>
    private readonly HashSet<Handle> _all = new();

    /// <summary>句柄总数（整棵树，含根句柄）。</summary>
    public int Count
    {
        get
        {
            lock (_gate) return _all.Count;
        }
    }

    /// <summary>
    /// 锚定根句柄（根键，无父，只出现在键位）。AT 创建根句柄时调用一次。
    /// </summary>
    public void SetRoot(Handle root)
    {
        ArgumentNullException.ThrowIfNull(root);
        lock (_gate) _all.Add(root);
    }

    /// <summary>
    /// 注册子句柄到父句柄下（申请即注册）。
    /// 一个句柄只能有一个父（严格树单父语义）；重复挂载抛异常。
    /// </summary>
    public void Add(Handle parent, Handle child)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(child);

        lock (_gate)
        {
            if (_parentOf.ContainsKey(child))
                throw new InvalidOperationException(
                    $"句柄 '{child.HandleId}' 已有父句柄，无法重复挂载（严格树单父语义被破坏）");

            if (!_children.TryGetValue(parent, out var list))
            {
                list = new List<Handle>();
                _children[parent] = list;
            }
            list.Add(child);
            _parentOf[child] = parent;
            _all.Add(parent);
            _all.Add(child);
        }
    }

    /// <summary>
    /// 删除唯一入口：从父句柄处删除子句柄。
    /// 同步执行：① 检测 child 后代非空则 fail-fast（先子后父不变量）② 从父的子列表注销 ③ 移除 child 键条目（此时后代已空）。
    /// </summary>
    public void RemoveChild(Handle parent, Handle child)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(child);

        lock (_gate)
        {
            // ① 后代检测：agent 子句柄必须先于父句柄销毁（先子后父不变量）。
            // tool 句柄短暂自销毁（完成即 DisposeInternal），不参与 agent 生命周期检测——
            // 否则 agent 在自身 tool 执行期间销毁（如 grill 验收者 AcceptAndReport 内 DestroyReviewer）
            // 会因 tool 句柄仍挂在自己句柄下而误触发检测抛异常，导致句柄无法释放、汇报链路断裂。
            if (_children.TryGetValue(child, out var grandchildren)
                && grandchildren.Exists(g => g is AgentHandle))
                throw new InvalidOperationException(
                    $"句柄 '{child.HandleId}' 仍有未销毁的 agent 子句柄，须先销毁子句柄（先子后父不变量被破坏）");

            // ② 从父的子列表注销
            if (_children.TryGetValue(parent, out var siblings))
            {
                siblings.Remove(child);
                if (siblings.Count == 0)
                    _children.Remove(parent);
            }

            // ③ 移除 child 作为键的条目（此时后代已空）
            _children.Remove(child);
            _parentOf.Remove(child);
            _all.Remove(child);
        }
    }

    /// <summary>
    /// 移除句柄（句柄自注销入口——句柄销毁时经 AT 调用）。
    /// 反查父句柄后走 <see cref="RemoveChild"/>；根句柄（无父）直接移除（后代应已空）。
    /// </summary>
    public void Remove(Handle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        var parent = GetParent(handle);
        if (parent is null)
        {
            lock (_gate)
            {
                // 根句柄：无父，直接移除（其 agent 后代应已销毁，否则 fail-fast；tool 句柄不参与检测）
                if (_children.TryGetValue(handle, out var grandchildren)
                    && grandchildren.Exists(g => g is AgentHandle))
                    throw new InvalidOperationException(
                        $"根句柄 '{handle.HandleId}' 仍有未销毁的 agent 子句柄，须先销毁子句柄");
                _children.Remove(handle);
                _all.Remove(handle);
            }
            return;
        }
        RemoveChild(parent, handle);
    }

    /// <summary>反查父句柄（句柄自注销用）。根句柄/未注册句柄返回 null。</summary>
    public Handle? GetParent(Handle child)
    {
        ArgumentNullException.ThrowIfNull(child);
        lock (_gate) return _parentOf.TryGetValue(child, out var parent) ? parent : null;
    }

    /// <summary>枚举子句柄（快照）。无子句柄返回空列表。</summary>
    public IReadOnlyList<Handle> GetChildren(Handle parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        lock (_gate) return _children.TryGetValue(parent, out var list) ? list.ToArray() : Array.Empty<Handle>();
    }

    /// <summary>按类型枚举子句柄（LINQ 派生）。</summary>
    public IReadOnlyList<T> GetChildren<T>(Handle parent) where T : Handle
        => GetChildren(parent).OfType<T>().ToList().AsReadOnly();

    /// <summary>整棵树扁平枚举全部句柄（快照，含根句柄）。</summary>
    public IReadOnlyList<Handle> AllHandles()
    {
        lock (_gate) return _all.ToArray();
    }
}
