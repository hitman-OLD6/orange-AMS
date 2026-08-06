namespace Orange.Ams.Modules;

/// <summary>
/// 单文件操作栈——undo 栈 + redo 栈 + 文件预期状态（LastKnownState）。
/// 纯数据结构：只定义栈行为与纯函数，不做 IO/锁/文件操作（由 FileOperationStore/FileHistoryModule 实现）。
/// 内部顺序：栈顶在末尾（追加=入栈、RemoveAt(Count-1)=出栈）。
/// 容量：各栈最新 <see cref="MaxStackSize"/> 条，Push 时自动滚动清理（D17）。
/// </summary>
public sealed class FileOperationStack
{
    /// <summary>单栈容量上限（最新 20 条，自动滚动清理）。</summary>
    public const int MaxStackSize = 20;

    private readonly List<FileOperation> _undoOps = new();
    private readonly List<FileOperation> _redoOps = new();

    /// <summary>操作目标文件绝对路径（栈身份，自描述）。</summary>
    public string FilePath { get; }

    /// <summary>
    /// 文件预期状态——操作栈推导的磁盘内容预期值（D16 外来修改检测的对比基准）。
    /// null 表示无预期：未跟踪，或 Delete 后预期文件不存在（模型层不区分，语义解释归上层）。
    /// </summary>
    public string? LastKnownState { get; private set; }

    /// <summary>undo 栈只读视图（栈顶在末尾，追加=入栈）。</summary>
    public IReadOnlyList<FileOperation> UndoStack => _undoOps;

    /// <summary>redo 栈只读视图（栈顶在末尾，追加=入栈）。</summary>
    public IReadOnlyList<FileOperation> RedoStack => _redoOps;

    /// <summary>创建文件操作栈。</summary>
    /// <param name="filePath">操作目标文件绝对路径。</param>
    /// <param name="lastKnownState">初始预期状态（读档恢复时传入，默认 null=未跟踪）。</param>
    public FileOperationStack(string filePath, string? lastKnownState = null)
    {
        FilePath = filePath;
        LastKnownState = lastKnownState;
    }

    /// <summary>
    /// 入 undo 栈并同步更新 <see cref="LastKnownState"/>（新操作应用后的预期状态）。
    /// 防御性校验：Replace/UndoReplace 在 LastKnownState=null（未跟踪）时拒绝，返回 false 且不改变栈状态。
    /// 新操作入栈时清空 redo 栈（Q12：文件被新修改后，旧 redo 历史基于过期状态失效，标准 undo/redo 语义）。
    /// </summary>
    public bool Push(FileOperation op)
    {
        if (!PushCore(op, _undoOps))
        {
            return false;
        }

        _redoOps.Clear(); // Q12：新修改使 redo 历史失效
        return true;
    }

    /// <summary>
    /// 入 redo 栈并同步更新 <see cref="LastKnownState"/>（撤销时应用的逆操作后的预期状态）。
    /// 校验规则与 <see cref="Push"/> 相同。
    /// </summary>
    public bool PushRedo(FileOperation op) => PushCore(op, _redoOps);

    private bool PushCore(FileOperation op, List<FileOperation> stack)
    {
        if (!TryComputeNextState(op, LastKnownState, out var next))
        {
            return false;
        }

        stack.Add(op);
        TrimStack(stack);
        LastKnownState = next;
        return true;
    }

    /// <summary>弹出 undo 栈顶操作。不更新 LastKnownState——撤销后由 PushRedo(逆操作) 同步预期状态。</summary>
    public FileOperation? Pop()
    {
        if (_undoOps.Count == 0)
        {
            return null;
        }

        var op = _undoOps[^1];
        _undoOps.RemoveAt(_undoOps.Count - 1);
        return op;
    }

    /// <summary>弹出 redo 栈顶操作。不更新 LastKnownState——重做后由 Push(重放操作) 同步预期状态。</summary>
    public FileOperation? PopRedo()
    {
        if (_redoOps.Count == 0)
        {
            return null;
        }

        var op = _redoOps[^1];
        _redoOps.RemoveAt(_redoOps.Count - 1);
        return op;
    }

    /// <summary>尝试查看 undo 栈顶操作（不出栈）。</summary>
    public bool TryPeek(out FileOperation? op)
    {
        if (_undoOps.Count == 0)
        {
            op = null;
            return false;
        }

        op = _undoOps[^1];
        return true;
    }

    /// <summary>尝试查看 redo 栈顶操作（不出栈）。</summary>
    public bool TryPeekRedo(out FileOperation? op)
    {
        if (_redoOps.Count == 0)
        {
            op = null;
            return false;
        }

        op = _redoOps[^1];
        return true;
    }

    /// <summary>清空双栈。LastKnownState 保留（文件实际状态未变，仅丢弃历史）。</summary>
    public void Clear()
    {
        _undoOps.Clear();
        _redoOps.Clear();
    }

    /// <summary>
    /// 设置预期状态基线（首编初始化用：未跟踪文件首次编辑时，以磁盘全文建立基线）。
    /// internal：仅供 FileOperationStore.Execute 内的首编初始化路径调用，不暴露给外部直接改写跟踪状态。
    /// </summary>
    internal void SetBaseline(string? state)
    {
        LastKnownState = state;
    }

    /// <summary>裁剪双栈至容量上限（读档加载超量数据后调用）。</summary>
    public void Trim()
    {
        TrimStack(_undoOps);
        TrimStack(_redoOps);
    }

    /// <summary>从栈顶向栈底遍历 undo 栈（供委托级批量撤销从栈顶连续扫描）。</summary>
    public IEnumerable<FileOperation> EnumerateFromTop()
    {
        for (var i = _undoOps.Count - 1; i >= 0; i--)
        {
            yield return _undoOps[i];
        }
    }

    private static void TrimStack(List<FileOperation> stack)
    {
        while (stack.Count > MaxStackSize)
        {
            stack.RemoveAt(0);
        }
    }

    /// <summary>
    /// 计算操作应用后的预期状态（纯函数，internal 供测试）。
    /// Write/UndoWrite → Content（Content=null 即删除文件 → 无预期）；Replace/UndoReplace → 替换后全文（current 为 null 时不可计算，返回 false）；
    /// Delete → null（文件不存在）；ExternalPatch/UndoExternalPatch → Content（外来修改被接受为新预期）。
    /// </summary>
    internal static bool TryComputeNextState(FileOperation op, string? current, out string? next)
    {
        switch (op.Type)
        {
            case OperationType.Write or OperationType.UndoWrite:
                next = op.Content;
                return true;
            case OperationType.Replace or OperationType.UndoReplace:
                if (current is null || op.OldText is null)
                {
                    next = null;
                    return false; // 未跟踪文件上执行替换，或替换对缺失：非法流程，显式拒绝
                }

                next = current.Replace(op.OldText, op.NewText);
                return true;
            case OperationType.Delete:
                next = null;
                return true;
            case OperationType.UndoDelete:
                // 撤销 Delete：恢复文件内容（Content=被删文件全量内容）→ 新预期状态
                next = op.Content;
                return true;
            case OperationType.ExternalPatch or OperationType.UndoExternalPatch:
                next = op.Content;
                return true;
            default:
                next = null;
                return false;
        }
    }
}
