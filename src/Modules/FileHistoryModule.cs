using System.Text;

using Orange.Ams.Tools;

namespace Orange.Ams.Modules;

/// <summary>
/// 文件历史模块——常驻普通模块，承载文件编辑撤销机制（操作栈/预期状态/外来修改补丁/委托级撤销）。
/// 框架每次文件操作（WriteFile/ReplaceInFile/DeleteFile）经 <see cref="ApplyOperation"/> 投递可逆原子操作类，
/// 由 <see cref="FileOperationStore"/> 持久化到 .ams/file-ops/ 镜像（工作区级，跨 agent 共享）。
/// 实现 IToolVisibilityContributor：有操作记录时贡献 UndoFileChange/ListFileOperations；
/// 本 agent 存在活跃委托（GetBackends 非空）时叠加 UndoDelegation。
/// OnDestroy 空实现——file-ops 为框架级持久历史，不随 agent 归档或销毁清理（Q8）。无归档读写、无 System。
/// </summary>
public sealed class FileHistoryModule : ModuleBase, IToolVisibilityContributor
{
    // ── 工具可见性名称（与 FileHistoryTools 的 [ToolFunction] 名称一致） ──
    private const string UndoFileChangeTool = "ams_UndoFileChange";
    private const string ListFileOperationsTool = "ams_ListFileOperations";
    private const string UndoDelegationTool = "ams_UndoDelegation";
    private const string BatchUndoTool = "ams_BatchUndo";
    private const string UndoLastTool = "ams_UndoLast";
    private const string RedoFileChangeTool = "RedoFileChange";
    private const string RedoLastTool = "RedoLast";

    /// <summary>工作区级 file-ops 存储（静态单例，跨 agent 共享 per-file 锁，S-Q1）。</summary>
    private FileOperationStore Store => FileOperationStore.GetInstance(Owner!.Config!.WorkspaceRoot);

    // ═══════════════════════════════════════════
    //  写入路径：ApplyOperation（三工具统一入口）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 投递一次文件操作（S-Q2 统一封装）。store.Execute 单锁周期内三步：
    /// (1) 首编基线：LastKnownState==null 且 diskContent!=null → SetBaseline(diskContent)（未跟踪文件首次编辑以磁盘全文建基线）；
    /// (2) 外来修改检测：LastKnownState!=null 且 diskContent!=null 且与预期不一致 → 自动 Push ExternalPatch（记录外部差异）；
    /// (3) Push operation（新操作入栈，同步预期状态并清空 redo）。
    /// 成功后镜像落盘；workspace 外路径返回 false 且不落盘。
    /// </summary>
    /// <param name="filePath">目标文件绝对路径。</param>
    /// <param name="operation">待投递的可逆原子操作（AgentId/DelegationId 已由调用方填写）。</param>
    /// <param name="diskContent">投递前磁盘最新文本（null=文件不存在或调用方不提供）。</param>
    public bool ApplyOperation(string filePath, FileOperation operation, string? diskContent)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(operation);

        return Store.Execute(filePath, stack =>
        {
            // (1) 首编基线：未跟踪文件首次编辑
            if (stack.LastKnownState is null && diskContent is not null)
            {
                stack.SetBaseline(diskContent);
            }

            // (2) 外来修改检测：磁盘与预期不一致 → 自动生成补丁操作（外部差异记录）
            if (stack.LastKnownState is not null
                && diskContent is not null
                && !string.Equals(stack.LastKnownState, diskContent, StringComparison.Ordinal))
            {
                var patch = new FileOperation
                {
                    Type = OperationType.ExternalPatch,
                    AgentId = operation.AgentId,
                    DelegationId = null,
                    ToolName = "ExternalPatch",
                    Patch = stack.LastKnownState, // 检测前文本（预期值）
                    Content = diskContent,        // 磁盘最新文本
                };
                stack.Push(patch);
            }

            // (3) 投递本次操作
            stack.Push(operation);
        });
    }

    // ═══════════════════════════════════════════
    //  单文件撤销：UndoFile
    // ═══════════════════════════════════════════

    /// <summary>
    /// 单文件撤销（S-Q3 流程，栈顶逆操作 + 出栈）。store.Execute 锁内：
    /// 校验 AgentId（栈顶操作须属于调用 agent，Q7 权限边界）→ GetInverse（MissingPatch 拒绝）
    /// → 逆操作原子写磁盘 → 成功后才 Pop + PushRedo（redo 栈供重放）。
    /// </summary>
    /// <param name="filePath">目标文件绝对路径。</param>
    /// <param name="agentId">调用 agent 的 Id（权限校验，栈顶 AgentId 须匹配）。</param>
    /// <returns>恢复信息（restoredPath=已撤销文件路径；errorMessage=失败原因，成功为 null）。</returns>
    public (string? RestoredPath, string? ErrorMessage) UndoFile(string filePath, string agentId)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(agentId);

        string? restoredPath = null;
        string? errorMessage = null;

        var executed = Store.Execute(filePath, stack =>
        {
            if (!stack.TryPeek(out var top) || top is null)
            {
                errorMessage = "该文件没有可撤销的文件操作";
                return;
            }

            if (!string.Equals(top.AgentId, agentId, StringComparison.Ordinal))
            {
                errorMessage = "栈顶操作不属于当前 agent，无法撤销";
                return;
            }

            var (inverse, reason) = top.GetInverse();
            if (inverse is null)
            {
                errorMessage = reason == InverseUnavailableReason.MissingPatch
                    ? "操作缺少修改前内容（patch），无法撤销"
                    : "不支持撤销该操作类型";
                return;
            }

            if (!ApplyInverseToDisk(stack.FilePath, inverse, out var applyError))
            {
                errorMessage = $"撤销写入磁盘失败: {applyError}";
                return;
            }

            // 成功后才变更栈状态：出栈 + 逆操作入 redo（同步预期状态）
            stack.Pop();
            stack.PushRedo(inverse);
            restoredPath = stack.FilePath;
        });

        if (!executed)
            return (null, "撤销失败: 路径不在工作区内");

        return (restoredPath, errorMessage);
    }

    // ═══════════════════════════════════════════
    //  委托级撤销：UndoDelegation
    // ═══════════════════════════════════════════

    /// <summary>
    /// 委托级批量撤销（S-Q4 流程）：父 agent 按 DelegationId 跨文件撤销其委托产生的全部操作。
    /// 权限校验：caller.DelegationHandler.GetBackends() 须包含该 delegationId（不含 → 拒绝）。
    /// 遍历 store.EnumeratePaths() 逐文件独立处理：锁内边 pop 边处理——栈顶 DelegationId 匹配则
    /// 逆操作写盘 + Pop + PushRedo（可连续撤销该文件上该委托的多条），栈顶不匹配即停止该文件；
    /// 异常 catch 跳过记录不中断整体（S-Q4）。
    /// </summary>
    /// <param name="delegationId">委托 ID（DelegationBackendModule.DelegationId，string）。</param>
    /// <param name="caller">调用 agent（父 agent，权限校验来源）。</param>
    /// <param name="recursive">是否递归到底层：true 时沿活跃委托树收集目标委托的子孙委托 DelegationId 一并撤销。</param>
    /// <returns>撤销汇总（undoneCount=成功撤销操作数；messages=逐文件结果描述）。</returns>
    public (int UndoneCount, IReadOnlyList<string> Messages) UndoDelegation(string delegationId, Agent caller, bool recursive = false)
    {
        ArgumentNullException.ThrowIfNull(delegationId);
        ArgumentNullException.ThrowIfNull(caller);

        var messages = new List<string>();

        // 权限校验（S8）：recursive=false 保持现状（Q7 仅直接委托）；recursive=true 放宽为委托子树内任意 DelegationId
        var backends = caller.DelegationHandler?.GetBackends() ?? [];
        if (!backends.Any(b => string.Equals(b.DelegationId, delegationId, StringComparison.Ordinal)))
        {
            if (!recursive)
            {
                return (0, new[] { $"无权限撤销委托 {delegationId}: 当前 agent 无此委托记录" });
            }

            var (_, scopeDelegationIds) = ResolveUndoScope(caller);
            if (!scopeDelegationIds.Contains(delegationId))
            {
                return (0, new[] { $"无权限撤销委托 {delegationId}: 不在当前 agent 委托子树内" });
            }
        }

        // 撤销目标集合：{delegationId} ∪ (recursive ? 后代委托 DelegationId : ∅)
        var targetIds = new HashSet<string>(StringComparer.Ordinal) { delegationId };
        if (recursive)
        {
            foreach (var desc in CollectDescendantDelegationIds(delegationId, caller))
                targetIds.Add(desc);
        }

        var undone = 0;
        foreach (var filePath in Store.EnumeratePaths())
        {
            var fileUndone = 0;
            var fileError = string.Empty;
            try
            {
                Store.Execute(filePath, stack =>
                {
                    // 边 pop 边处理：栈顶匹配则连续撤销，不匹配停止该文件
                    while (true)
                    {
                        if (!stack.TryPeek(out var top) || top is null)
                            break;
                        if (top.DelegationId is null || !targetIds.Contains(top.DelegationId))
                            break;

                        var (inverse, reason) = top.GetInverse();
                        if (inverse is null)
                        {
                            fileError = reason == InverseUnavailableReason.MissingPatch
                                ? "存在缺少修改前内容（patch）的操作，无法继续撤销"
                                : "存在不支持撤销的操作类型";
                            break;
                        }

                        if (!ApplyInverseToDisk(stack.FilePath, inverse, out var applyError))
                        {
                            fileError = $"写入磁盘失败: {applyError}";
                            break;
                        }

                        stack.Pop();
                        stack.PushRedo(inverse);
                        fileUndone++;
                    }
                });
            }
            catch (Exception ex)
            {
                fileError = $"异常: {ex.Message}";
            }

            if (fileUndone > 0)
            {
                undone += fileUndone;
                messages.Add($"已撤销 {Path.GetFileName(filePath)}: {fileUndone} 条操作");
            }
            else if (fileError.Length > 0)
            {
                messages.Add($"跳过 {Path.GetFileName(filePath)}: {fileError}");
            }
        }

        if (undone == 0 && messages.Count == 0)
            messages.Add("未找到该委托产生的文件操作记录");

        return (undone, messages);
    }

    /// <summary>
    /// 收集目标委托的后代 DelegationId 集合（S8，递归，仅活跃委托树）。不含目标自身。
    /// 沿目标后端的 ChildAgentId → AgentRegistry → 子 agent 的 GetBackends 递归至叶子。
    /// 目标后端无子 agent（非 SubAgent 类型/已销毁）→ 空集合。
    /// </summary>
    private static HashSet<string> CollectDescendantDelegationIds(string targetDelegationId, Agent caller)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<Guid>();

        DelegationBackendModule? target = null;
        foreach (var backend in caller.DelegationHandler?.GetBackends()
                     ?? Enumerable.Empty<DelegationBackendModule>())
        {
            if (string.Equals(backend.DelegationId, targetDelegationId, StringComparison.Ordinal))
            {
                target = backend;
                break;
            }
        }

        if (target is not SubAgentBackendModule rootSub)
            return result;

        var queue = new Queue<Guid>();
        if (visited.Add(rootSub.ChildAgentId))
            queue.Enqueue(rootSub.ChildAgentId);

        while (queue.Count > 0)
        {
            var agentId = queue.Dequeue();
            var agent = AgentRegistry.Get(agentId);
            if (agent is null)
                continue; // 活跃委托树边界（Q6a）

            foreach (var backend in agent.DelegationHandler?.GetBackends()
                         ?? Enumerable.Empty<DelegationBackendModule>())
            {
                if (!string.IsNullOrEmpty(backend.DelegationId))
                    result.Add(backend.DelegationId);
                if (backend is SubAgentBackendModule sub && visited.Add(sub.ChildAgentId))
                    queue.Enqueue(sub.ChildAgentId);
            }
        }

        return result;
    }

    // ═══════════════════════════════════════════
    //  批量撤销引擎：BatchUndo / UndoLast
    // ═══════════════════════════════════════════

    /// <summary>
    /// 批量撤销核心引擎（S7）：全局 LIFO 连续扫描。
    /// 参与文件 = pathPrefix（已解析的绝对路径前缀，OrdinalIgnoreCase）过滤后的全部有记录文件；
    /// 候选 = 各文件 undo 栈顶；每轮取全局 timestamp 最大的候选：
    /// - from 有值且 op.Timestamp &lt; from → 该文件退出（栈内时间单调，更旧操作必更早）；
    /// - op.AgentId 不在撤销作用域（agentIds）→ 该文件退出（挡路，不误撤，防止越权）；
    /// - 否则逆操作写盘成功 → Pop + PushRedo、计数、该文件新栈顶进入候选；写盘失败 → 该文件退出并记录。
    /// countLimit（UndoLast 用）达到 → 提前结束。
    /// 跨文件 continue-on-error：单文件失败不影响其他文件，汇总报告。
    /// </summary>
    /// <param name="caller">调用 agent（授权来源，撤销作用域判定）。</param>
    /// <param name="pathPrefix">绝对路径前缀（可为 null=全部文件）。</param>
    /// <param name="from">时间边界（含）：仅撤销 timestamp &gt;= from 的操作；null=不限制。</param>
    /// <param name="countLimit">撤销条数上限（UndoLast 用）；null=不限制。</param>
    internal (int Undone, IReadOnlyList<string> Messages) RunBatchUndo(
        Agent caller, string? pathPrefix, DateTime? from, int? countLimit)
    {
        var (agentIds, _) = ResolveUndoScope(caller);
        var messages = new List<string>();
        var undone = 0;

        var normalizedPrefix = NormalizePathPrefix(pathPrefix);
        var candidates = new Dictionary<string, FileOperation?>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Store.EnumeratePaths())
        {
            if (normalizedPrefix is not null && !IsUnderPrefix(path, normalizedPrefix))
                continue;
            candidates[path] = null; // 惰性加载栈顶
        }

        while (true)
        {
            // 选出全局 timestamp 最大的候选（栈顶）
            string? bestFile = null;
            FileOperation? bestOp = null;
            foreach (var (file, cached) in candidates)
            {
                var op = cached ?? PeekTop(file);
                if (op is null)
                    continue;
                if (bestOp is null || op.Timestamp > bestOp.Timestamp)
                {
                    bestFile = file;
                    bestOp = op;
                }
            }

            if (bestFile is null || bestOp is null)
                break; // 无可撤

            // 时间边界：栈内时间单调，栈顶早于 from → 该文件整体退出
            if (from is { } f && bestOp.Timestamp < f)
            {
                candidates.Remove(bestFile);
                continue;
            }

            // 作用域校验：栈顶越权 → 该文件退出（挡路，不误撤）
            if (!agentIds.Contains(bestOp.AgentId))
            {
                candidates.Remove(bestFile);
                continue;
            }

            // 文件内原子撤销：写盘成功 → Pop + PushRedo（store.Execute 锁内）
            var inverseApplied = false;
            var fileError = string.Empty;
            Store.Execute(bestFile, stack =>
            {
                if (!stack.TryPeek(out var top) || top is null)
                    return;
                if (top.OpId != bestOp.OpId)
                    return; // 并发变更，本轮放弃该文件
                var (inverse, reason) = top.GetInverse();
                if (inverse is null)
                {
                    fileError = reason == InverseUnavailableReason.MissingPatch
                        ? "操作缺少修改前内容（patch），无法撤销"
                        : "不支持撤销该操作类型";
                    return;
                }
                if (!ApplyInverseToDisk(stack.FilePath, inverse, out var applyError))
                {
                    fileError = $"写入磁盘失败: {applyError}";
                    return;
                }
                stack.Pop();
                stack.PushRedo(inverse);
                inverseApplied = true;
            });

            if (inverseApplied)
            {
                undone++;
                candidates[bestFile] = null; // 重新加载该文件新栈顶
                if (countLimit is { } limit && undone >= limit)
                    break;
            }
            else
            {
                candidates.Remove(bestFile); // 该文件退出（不可撤销/失败）
                if (fileError.Length > 0)
                    messages.Add($"跳过 {Path.GetFileName(bestFile)}: {fileError}");
            }
        }

        if (undone == 0 && messages.Count == 0)
            messages.Add("未找到符合条件的文件操作记录");

        return (undone, messages);
    }

    /// <summary>取文件 undo 栈顶操作（栈不存在/空 → null）。</summary>
    private FileOperation? PeekTop(string filePath)
    {
        var stack = Store.Load(filePath);
        return stack?.TryPeek(out var op) == true ? op : null;
    }

    /// <summary>规范化路径前缀（TrimEnd 分隔符；非法路径返回 null=不过滤）。</summary>
    private static string? NormalizePathPrefix(string? pathPrefix)
    {
        if (string.IsNullOrWhiteSpace(pathPrefix))
            return null;
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(pathPrefix));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>文件是否位于前缀路径之下（自身或子路径，OrdinalIgnoreCase）。</summary>
    private static bool IsUnderPrefix(string filePath, string prefix)
    {
        var file = Path.TrimEndingDirectorySeparator(filePath);
        return file.Equals(prefix, StringComparison.OrdinalIgnoreCase)
               || file.StartsWith(prefix + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    // ═══════════════════════════════════════════
    //  重做：RedoFile / RedoLast
    // ═══════════════════════════════════════════

    /// <summary>
    /// 单文件重做（S9，与 UndoFile 对称）：redo 栈顶逆操作应用回磁盘 + PopRedo + Push（入 undo 栈）。
    /// 授权：redo 栈顶逆操作 AgentId 须在调用 agent 撤销作用域内（逆操作继承原操作归属）。
    /// </summary>
    /// <param name="filePath">目标文件绝对路径。</param>
    /// <param name="caller">调用 agent（授权来源）。</param>
    /// <returns>恢复信息（restoredPath=已重做文件路径；errorMessage=失败原因，成功为 null）。</returns>
    public (string? RestoredPath, string? ErrorMessage) RedoFile(string filePath, Agent caller)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        ArgumentNullException.ThrowIfNull(caller);

        var (agentIds, _) = ResolveUndoScope(caller);
        string? restoredPath = null;
        string? errorMessage = null;

        var executed = Store.Execute(filePath, stack =>
        {
            if (!stack.TryPeekRedo(out var top) || top is null)
            {
                errorMessage = "该文件没有可重做的操作";
                return;
            }

            if (!agentIds.Contains(top.AgentId))
            {
                errorMessage = "redo 栈顶操作不属于当前 agent 的撤销作用域，无法重做";
                return;
            }

            // redo 栈存逆操作；重做 = 求逆得原操作后正向应用
            var (original, reason) = top.GetInverse();
            if (original is null)
            {
                errorMessage = reason == InverseUnavailableReason.MissingPatch
                    ? "操作缺少修改前内容（patch），无法重做"
                    : "不支持重做该操作类型";
                return;
            }

            if (!ApplyOperationToDisk(stack.FilePath, original, out var applyError))
            {
                errorMessage = $"重做写入磁盘失败: {applyError}";
                return;
            }

            // 成功后才变更栈状态：出 redo + 重放原操作入 undo（同步预期状态）
            stack.PopRedo();
            stack.Push(original);
            restoredPath = stack.FilePath;
        });

        if (!executed)
            return (null, "重做失败: 路径不在工作区内");

        return (restoredPath, errorMessage);
    }

    /// <summary>
    /// 全局重做最近 count 条（S9，与 UndoLast 对称）：各文件 redo 栈顶按全局时间降序，
    /// 作用域校验（逆操作 AgentId ∈ 作用域）后应用重放，直到重做 count 条或无可重做。
    /// 越权栈顶 → 该文件退出（挡路，不重做）。跨文件 continue-on-error。
    /// </summary>
    /// <param name="count">重做条数上限（&gt; 0）。</param>
    /// <param name="caller">调用 agent（授权来源）。</param>
    /// <returns>重做汇总（redoneCount=成功重做操作数；messages=跳过原因）。</returns>
    public (int RedoneCount, IReadOnlyList<string> Messages) RedoLast(int count, Agent caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (count <= 0)
            return (0, new[] { "重做条数必须大于 0" });

        var (agentIds, _) = ResolveUndoScope(caller);
        var messages = new List<string>();
        var redone = 0;

        var candidates = new Dictionary<string, FileOperation?>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Store.EnumeratePaths())
            candidates[path] = null; // 惰性加载 redo 栈顶

        while (true)
        {
            string? bestFile = null;
            FileOperation? bestOp = null;
            foreach (var (file, cached) in candidates)
            {
                var op = cached ?? PeekRedoTop(file);
                if (op is null)
                    continue;
                if (bestOp is null || op.Timestamp > bestOp.Timestamp)
                {
                    bestFile = file;
                    bestOp = op;
                }
            }

            if (bestFile is null || bestOp is null)
                break;

            if (!agentIds.Contains(bestOp.AgentId))
            {
                candidates.Remove(bestFile); // 越权挡路，停止该文件
                continue;
            }

            var applied = false;
            var fileError = string.Empty;
            Store.Execute(bestFile, stack =>
            {
                if (!stack.TryPeekRedo(out var top) || top is null)
                    return;
                if (top.OpId != bestOp.OpId)
                    return; // 并发变更，本轮放弃该文件
                var (original, reason) = top.GetInverse();
                if (original is null)
                {
                    fileError = reason == InverseUnavailableReason.MissingPatch
                        ? "操作缺少修改前内容（patch），无法重做"
                        : "不支持重做该操作类型";
                    return;
                }
                if (!ApplyOperationToDisk(stack.FilePath, original, out var applyError))
                {
                    fileError = $"写入磁盘失败: {applyError}";
                    return;
                }
                stack.PopRedo();
                stack.Push(original);
                applied = true;
            });

            if (applied)
            {
                redone++;
                candidates[bestFile] = null;
                if (redone >= count)
                    break;
            }
            else
            {
                candidates.Remove(bestFile);
                if (fileError.Length > 0)
                    messages.Add($"跳过 {Path.GetFileName(bestFile)}: {fileError}");
            }
        }

        if (redone == 0 && messages.Count == 0)
            messages.Add("未找到可重做的文件操作记录");

        return (redone, messages);
    }

    /// <summary>取文件 redo 栈顶操作（栈不存在/空 → null）。</summary>
    private FileOperation? PeekRedoTop(string filePath)
    {
        var stack = Store.Load(filePath);
        return stack?.TryPeekRedo(out var op) == true ? op : null;
    }

    /// <summary>
    /// 将正向操作应用到磁盘（重做用，与 <see cref="ApplyInverseToDisk"/> 对称）。
    /// Write → Content 写回（Content=null 视为错误，正向写入不应为 null）；
    /// Replace → 读当前内容替换后写回；Delete → 删除文件；ExternalPatch → Content 写回。
    /// </summary>
    private static bool ApplyOperationToDisk(string filePath, FileOperation op, out string error)
    {
        error = string.Empty;
        try
        {
            switch (op.Type)
            {
                case OperationType.Write:
                case OperationType.ExternalPatch:
                    if (op.Content is null)
                    {
                        error = "写入内容缺失";
                        return false;
                    }
                    WriteAllTextAtomic(filePath, op.Content);
                    return true;

                case OperationType.Delete:
                    if (File.Exists(filePath))
                        File.Delete(filePath);
                    return true;

                case OperationType.Replace:
                    if (op.OldText is null || op.NewText is null)
                    {
                        error = "替换对缺失（OldText/NewText）";
                        return false;
                    }
                    if (!File.Exists(filePath))
                    {
                        error = "文件不存在";
                        return false;
                    }
                    var content = ReadAllTextWithShare(filePath);
                    WriteAllTextAtomic(filePath, content.Replace(op.OldText, op.NewText));
                    return true;

                default:
                    error = $"不支持的操作类型: {op.Type}";
                    return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    // ═══════════════════════════════════════════
    //  列出操作：ListOperations
    // ═══════════════════════════════════════════

    /// <summary>操作摘要（不含内容，供列表展示）。</summary>
    public sealed record OperationSummary(
        string Type,
        string AgentId,
        string? DelegationId,
        DateTime Timestamp,
        string? ToolName,
        string Description,
        bool CanUndo,
        string? CanUndoReason);

    /// <summary>
    /// 列出文件操作记录（Q13：filePath 为 null 时列出全部文件的操作）。按 undo 栈从栈顶到栈底（最新在前）。
    /// 摘要不含内容字段（Content/OldText/NewText/Patch）。
    /// </summary>
    /// <param name="filePath">目标文件绝对路径；null=全部文件。</param>
    /// <returns>操作摘要列表（每项含文件路径 + 操作摘要）。</returns>
    public IReadOnlyList<(string FilePath, OperationSummary Summary)> ListOperations(string? filePath)
    {
        var result = new List<(string, OperationSummary)>();

        if (filePath is null)
        {
            foreach (var stack in Store.EnumerateAll())
            {
                CollectStackSummaries(stack, result);
            }
        }
        else
        {
            var stack = Store.Load(filePath);
            if (stack is not null)
            {
                CollectStackSummaries(stack, result);
            }
        }

        return result;
    }

    // ═══════════════════════════════════════════
    //  委托归属解析（Q4：工具内查询）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 解析当前 agent 的委托 ID（用于文件操作标记归属）。
    /// 子 agent 被父 agent 委托时，其 DelegationModule.ParentDelegationHandler
    /// 能按 ChildAgentId 查到对应后端模块，取其 DelegationId（string）。
    /// 非委托子 agent 或无委托关系 → null。
    /// </summary>
    public static string? ResolveCurrentDelegationId(Agent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        var delegation = agent.GetModule<DelegationModule>();
        if (delegation is null)
            return null;
        var backend = delegation.ParentDelegationHandler?.FindByChildAgentId(agent.Id);
        return backend?.DelegationId;
    }

    /// <summary>
    /// 解析撤销作用域（S6，DFS 实时收集）：调用 agent 可操作的操作集合 =
    /// 自己直接产生的操作 + 自身及全部后代委托（递归到底层）产生的操作。
    /// 收集 agentIds（作用域判定，AgentId 格式 Guid ToString("N")）与 delegationIds（委托撤销授权）。
    /// 仅覆盖活跃委托树（AgentRegistry 中的 agent）；已归档/销毁的后代委托链自动截断（Q6a）。HashSet 防环。
    /// </summary>
    internal static (HashSet<string> AgentIds, HashSet<string> DelegationIds) ResolveUndoScope(Agent caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var agentIds = new HashSet<string>(StringComparer.Ordinal) { caller.Id.ToString("N") };
        var delegationIds = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<Guid> { caller.Id };
        var queue = new Queue<Agent>();
        queue.Enqueue(caller);

        while (queue.Count > 0)
        {
            var agent = queue.Dequeue();
            var backends = agent.DelegationHandler?.GetBackends()
                           ?? Enumerable.Empty<DelegationBackendModule>();
            foreach (var backend in backends)
            {
                if (!string.IsNullOrEmpty(backend.DelegationId))
                    delegationIds.Add(backend.DelegationId);

                if (backend is SubAgentBackendModule sub && visited.Add(sub.ChildAgentId))
                {
                    var child = AgentRegistry.Get(sub.ChildAgentId);
                    if (child is not null)
                    {
                        agentIds.Add(child.Id.ToString("N"));
                        queue.Enqueue(child);
                    }
                }
            }
        }

        return (agentIds, delegationIds);
    }

    // ═══════════════════════════════════════════
    //  IToolVisibilityContributor（S-Q5 三态规则）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 可见性门控（S12）：有操作记录 → {UndoFileChange, ListFileOperations, BatchUndo, UndoLast}；
    /// 有记录且存在 redo → +{RedoFileChange, RedoLast}；有活跃委托 → +{UndoDelegation}；均无 → 空集（弃权）。
    /// </summary>
    public IReadOnlyCollection<string> GetVisibleTools()
    {
        var tools = new HashSet<string>(StringComparer.Ordinal);

        var hasRecords = Store.EnumeratePaths().Any();
        if (hasRecords)
        {
            tools.Add(UndoFileChangeTool);
            tools.Add(ListFileOperationsTool);
            tools.Add(BatchUndoTool);
            tools.Add(UndoLastTool);

            if (Store.HasAnyRedo())
            {
                tools.Add(RedoFileChangeTool);
                tools.Add(RedoLastTool);
            }
        }

        if (Owner?.DelegationHandler?.GetBackends().Count > 0)
        {
            tools.Add(UndoDelegationTool);
        }

        return tools;
    }

    // ═══════════════════════════════════════════
    //  OnDestroy（Q8：不清理 file-ops，空实现）
    // ═══════════════════════════════════════════

    /// <summary>不清理 .ams/file-ops——文件操作为框架级持久历史，与 agent 归档/销毁无关（Q8）。</summary>
    protected internal override void OnDestroy()
    {
        // 空实现：file-ops 由框架负责储存和读取，agent 销毁不影响
        base.OnDestroy();
    }

    // ═══════════════════════════════════════════
    //  私有辅助
    // ═══════════════════════════════════════════

    private static void CollectStackSummaries(FileOperationStack stack, List<(string, OperationSummary)> result)
    {
        // 从栈顶到栈底（最新在前）
        foreach (var op in stack.UndoStack.Reverse())
        {
            result.Add((stack.FilePath, ToSummary(stack.FilePath, op)));
        }
    }

    /// <summary>
    /// 构造操作摘要（S4/S5）：ToolName 缺省（旧镜像）按 Type 降级推导；
    /// Description 由操作参数运行时生成；CanUndo 由 GetInverse 推导。
    /// </summary>
    private static OperationSummary ToSummary(string filePath, FileOperation op)
    {
        var (inverse, reason) = op.GetInverse();
        return new OperationSummary(
            Type: op.Type.ToString(),
            AgentId: op.AgentId,
            DelegationId: op.DelegationId,
            Timestamp: op.Timestamp,
            ToolName: string.IsNullOrEmpty(op.ToolName) ? DeriveToolName(op.Type) : op.ToolName,
            Description: Describe(filePath, op),
            CanUndo: inverse is not null,
            CanUndoReason: inverse is null
                ? (reason == InverseUnavailableReason.MissingPatch ? "缺少修改前内容（patch）" : "不支持撤销该操作类型")
                : null);
    }

    /// <summary>ToolName 降级推导：Type → 来源工具名（旧镜像无 ToolName 字段时使用）。</summary>
    private static string DeriveToolName(OperationType type) => type switch
    {
        OperationType.Write => "basis_WriteFile",
        OperationType.Replace => "basis_ReplaceInFile",
        OperationType.Delete => "basis_DeleteFile",
        OperationType.ExternalPatch => "ExternalPatch",
        OperationType.UndoWrite => "basis_WriteFile",
        OperationType.UndoReplace => "basis_ReplaceInFile",
        OperationType.UndoDelete => "basis_DeleteFile",
        OperationType.UndoExternalPatch => "ExternalPatch",
        _ => type.ToString(),
    };

    /// <summary>人类可读操作描述（运行时推导，不落盘）。Replace 的替换文本截断至 50 字符防超长。</summary>
    private static string Describe(string filePath, FileOperation op)
    {
        var relative = Path.GetFileName(filePath);
        var truncate = (string? s) => s is null ? "<null>" : (s.Length > 50 ? s[..50] + "…" : s);

        string baseDesc = op.Type switch
        {
            OperationType.Write => $"写入文件 {relative}",
            OperationType.Replace => $"替换文本: {truncate(op.OldText)} → {truncate(op.NewText)}",
            OperationType.Delete => $"删除文件 {relative}",
            OperationType.ExternalPatch => "检测到外部修改（磁盘与预期不一致）",
            OperationType.UndoWrite => $"撤销写入（恢复文件 {relative}）",
            OperationType.UndoReplace => $"撤销替换: {truncate(op.OldText)} → {truncate(op.NewText)}",
            OperationType.UndoDelete => $"撤销删除（重建文件 {relative}）",
            OperationType.UndoExternalPatch => "撤销外部修改（恢复检测前内容）",
            _ => op.Type.ToString(),
        };

        if (op.Type.ToString().StartsWith("Undo", StringComparison.Ordinal))
            return "撤销：" + baseDesc;
        return baseDesc;
    }

    /// <summary>
    /// 将逆操作应用到磁盘（原子写：同目录临时文件 + File.Move 覆盖，避免并发读到半写文件）。
    /// 逆操作类型语义：
    /// UndoWrite → Content 非 null 写回 Content（原新建的 UndoWrite.Content=null → 删除文件）；
    /// UndoReplace → OldText/NewText 为互换后的替换对，读当前内容替换后写回；
    /// UndoDelete → Content=被删文件全量内容，重建文件；
    /// UndoExternalPatch → Content=检测前文本，写回恢复。
    /// 写临时文件统一 UTF-8 无 BOM（与 BasicTools 一致）。
    /// </summary>
    private static bool ApplyInverseToDisk(string filePath, FileOperation inverse, out string error)
    {
        error = string.Empty;
        try
        {
            switch (inverse.Type)
            {
                case OperationType.UndoWrite:
                case OperationType.UndoDelete:
                case OperationType.UndoExternalPatch:
                    if (inverse.Content is null)
                    {
                        // 撤销新建（UndoWrite.Content=null）：删除文件
                        if (File.Exists(filePath))
                            File.Delete(filePath);
                    }
                    else
                    {
                        WriteAllTextAtomic(filePath, inverse.Content);
                    }
                    return true;

                case OperationType.UndoReplace:
                    if (inverse.OldText is null || inverse.NewText is null)
                    {
                        error = "替换对缺失（OldText/NewText）";
                        return false;
                    }
                    if (!File.Exists(filePath))
                    {
                        error = "文件不存在";
                        return false;
                    }
                    var content = ReadAllTextWithShare(filePath);
                    WriteAllTextAtomic(filePath, content.Replace(inverse.OldText, inverse.NewText));
                    return true;

                default:
                    error = $"不支持的操作类型: {inverse.Type}";
                    return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>原子写：同目录临时文件 + File.Move 覆盖（正常路径不产生半写文件）。</summary>
    private static void WriteAllTextAtomic(string filePath, string content)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (dir is not null && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        var tmp = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tmp, filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
            {
                try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>并发安全读取文件全文（FileShare.ReadWrite，与 BasicTools.ReadAllTextWithShare 一致）。</summary>
    private static string ReadAllTextWithShare(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(fs, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
