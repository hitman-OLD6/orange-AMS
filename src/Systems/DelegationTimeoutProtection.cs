namespace Orange.Ams;

/// <summary>
/// 委托超时保护静态 helper--替代原 LinkedCts.CancelAfter(timeout) 直接取消路径。
/// 提供超时保护设置与清理，供 SubAgentBackendSystem 和 PhasedPlanningBackendSystem 共享。
/// 流程：超时 Timer 触发 -> 激活 ReportExtractionModule（工具没收 + 提示 + 取消请求 CT）
///       -> 设 IsInGracePeriod -> 启动 5 分钟宽限期 Timer
///       -> 宽限期到期：构造超时汇报 + Cancel LinkedCts。
/// 宽限期内子 Agent 自主 SubmitReport = 正常完成。
/// </summary>
internal static class DelegationTimeoutProtection
{
    /// <summary>宽限期时长（5 分钟）。</summary>
    private static readonly TimeSpan GracePeriod = TimeSpan.FromMinutes(5);

    /// <summary>
    /// 设置超时保护：确保 ReportExtractionModule 已注册 + 创建没收 Timer。
    /// 在子 Agent 创建/恢复后、RunAsync 前调用。
    /// </summary>
    /// <param name="module">委托后端模块（持 Timer 字段）。</param>
    /// <param name="childAgent">子 Agent。</param>
    /// <param name="linkedCts">委托级 CTS（宽限期到期时 Cancel）。</param>
    /// <param name="timeout">超时时长。</param>
    public static void Setup(
        GrillCapableBackendModule module,
        Agent childAgent,
        CancellationTokenSource linkedCts,
        TimeSpan timeout)
    {
        // R3(a): 清理旧 Timer（ReactivateAsync 复用模块时旧 Timer 可能残留）
        module.ConfiscationTimer?.Dispose();
        module.GracePeriodTimer?.Dispose();
        module.ConfiscationTimer = null;
        module.GracePeriodTimer = null;

        // 1. 确保 ReportExtractionModule 已注册（休眠态）
        var extractionModule = EnsureReportExtractionModule(childAgent);

        // 2. 创建没收 Timer（替代 CancelAfter）
        module.ConfiscationTimer = new Timer(_ =>
        {
            // 已有汇报（子 Agent 在超时前完成），不触发没收
            if (module.HasReport) return;

            // 激活汇报提取模块（工具没收 + 提示注入 + 取消当前请求 CT）
            extractionModule.Activate();

            // 设宽限期标志（DelegationFlowMonitor 检查此标志跳过 cancel）
            module.IsInGracePeriod = true;

            // 启动宽限期硬 Timer
            module.GracePeriodTimer = new Timer(_ =>
            {
                // 幂等：已有汇报则不重复构造
                if (module.HasReport) return;

                module.WriteReport("Failure",
                    """{"error":"委托超时","summary":"宽限期(5分钟)内未提交汇报，强制构造超时汇报"}""");
                // R3(b): 防御性 try-catch--linkedCts 可能已被 Dispose（OnDestroy/ReadArchive 等）
                try
                {
                    linkedCts.Cancel();
                }
                catch (ObjectDisposedException) { }
            }, null, GracePeriod, Timeout.InfiniteTimeSpan);
        }, null, timeout, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// 清理超时保护资源：Dispose Timer + 复位 IsInGracePeriod。
    /// 在 childRunTask 完成后调用。
    /// </summary>
    public static void Cleanup(GrillCapableBackendModule module)
    {
        module.ConfiscationTimer?.Dispose();
        module.ConfiscationTimer = null;
        module.GracePeriodTimer?.Dispose();
        module.GracePeriodTimer = null;
        module.IsInGracePeriod = false;
    }

    /// <summary>
    /// 确保子 Agent 上有且仅有一个休眠态 ReportExtractionModule。
    /// 若已存在（可能是从上次运行残留的已激活模块或读档恢复的模块），移除后新建。
    /// </summary>
    private static ReportExtractionModule EnsureReportExtractionModule(Agent childAgent)
    {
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
