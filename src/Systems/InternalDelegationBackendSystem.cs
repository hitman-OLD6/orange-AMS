using System.Text.Json;

namespace Orange.Ams;

/// <summary>
/// 内部委托后端 System--同 agent 内 role 切换执行委托。
/// 实现 IDelegationBackendSystem 接口，执行流程：
/// 记录原 RoleId -> 格式化委托 -> 创建被委托侧上下文模块 -> await 汇报 -> 移除上下文模块 -> handle.SetReport。
/// 不创建子 Agent，不投递 RoleSwitchSignal（切目标由触发 tool 投递，切回由 SubmitReport 投递）。
/// </summary>
public sealed class InternalDelegationBackendSystem : SystemBase, IDelegationBackendSystem
{
    private InternalDelegationBackendModule Module => (InternalDelegationBackendModule)Host;

    public InternalDelegationBackendSystem(InternalDelegationBackendModule host, Agent owner) : base(host, owner) { }

    // ═══════════════════════════════════════════
    //  IDelegationBackendSystem 实现
    // ═══════════════════════════════════════════

    /// <summary>
    /// 执行内部委托：记录原 RoleId -> 创建被委托侧上下文模块 -> await ReportTcs -> 清理 -> SetReport。
    /// 不投递 RoleSwitchSignal（切目标由触发 tool 投递，切回由 SubmitReport 投递）。
    /// </summary>
    public async Task ExecuteAsync(DelegationHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        InternalDelegationContextModule? contextModule = null;
        try
        {
            // 1. 记录原 RoleId--仅在工具未同步设置时回退（兼容旧路径）
            // RequestContextCompression/RequestInternalDelegation 已在 PostSignal 前同步设置 OriginRoleId，
            // 消除了 Task.Run 竞态。此处仅作为兜底。
            if (string.IsNullOrEmpty(Module.OriginRoleId))
                Module.OriginRoleId = TryExtractOriginRoleId(Module.DelegationJson)
                    ?? Owner.Role?.RoleId ?? "";

            // 2. 格式化委托内容
            var def = DelegationTypeRegistry.Get(Module.DelegationTypeId)
                ?? throw new InvalidOperationException($"委托类型 '{Module.DelegationTypeId}' 未注册");
            var formattedDelegation = DelegationFormatter.Format(def, Module.DelegationJson);

            // 3. 创建被委托侧上下文模块
            contextModule = new InternalDelegationContextModule(formattedDelegation, Module);

            // 4. 注册到 Owner agent
            contextModule.Register(Owner);
            Owner.ContextManager!.RegisterContributor(contextModule);
            Owner.ToolRegistry!.RegisterVisibilityContributor(contextModule);

            // 5. 标记执行中
            Module.IsActive = true;

            // 6. 等待 SubmitReport 触发 ReportTcs
            // C3 修复：添加超时保护，防止 LLM 从未调用 SubmitReport 时永久挂起
            var backendTimeout = Owner.Config!.DefaultDelegationTimeout;
            using var reportTimeoutCts = new CancellationTokenSource(backendTimeout);
            var report = await Module.ReportTcs.Task
                .WaitAsync(reportTimeoutCts.Token)
                .ConfigureAwait(false);

            // 7. 标记完成
            Module.IsActive = false;

            // 7b. ContextCompression 委托完成后清理 CompressionRole 记录
            // 物理删除所有 OwnerRoleId=="CompressionRole" 的 ParseResultEntry（含 SubmitReport 调用记录）。
            // 使下次 CompressionRole 运行时仅看到对话历史和投影，不看到上次压缩的操作过程。
            // 竞态说明：SubmitReport 的 ToolResultRecord 可能在清理后写入 orphan entry，
            // 但 SetToolResult 只更新内部字典不重新加入列表，不进入上下文构建，无害。
            if (Module.DelegationTypeId == "ContextCompression")
            {
                Owner.Conversation?.RemoveEntriesByOwnerRoleId("CompressionRole");
            }

            // 8. 移除 contextModule
            CleanupContextModule(contextModule);

            // 9. 注销后端模块的上下文贡献--防止 HasReport=true 后持续向 delegation section 注入汇报，
            // 导致压缩汇报泄漏到其他阶段（如 Phase 3 执行阶段）
            CleanupBackendModule();

            // 10. 归还控制权
            handle.SetReport(report);
        }
        catch (OperationCanceledException)
        {
            Module.IsActive = false;
            CleanupContextModule(contextModule);
            CleanupBackendModule();
            Module.WriteReport("Failure",
                """{"error":"internal_delegation_canceled","summary":"内部委托被中断"}""");
            handle.SetReport(new Report("Failure", Module.ReportJson!));
        }
        catch (Exception ex)
        {
            Module.IsActive = false;
            CleanupContextModule(contextModule);
            CleanupBackendModule();
            var errorJson = JsonSerializer.Serialize(new { error = ex.Message, summary = "内部委托执行异常" });
            Module.WriteReport("Failure", errorJson);
            handle.SetReport(new Report("Failure", errorJson));
        }
    }

    /// <summary>中断委托--ReportTcs 设为 Failure（fire-and-forget）。</summary>
    public void Abort()
    {
        Module.ReportTcs.TrySetResult(new Report("Failure",
            """{"error":"internal_delegation_aborted","summary":"内部委托被中断"}"""));
    }

    /// <summary>
    /// 归档委托--无子 Agent 归档（与 SubAgentBackendSystem.Archive 不同）。
    /// role 状态已在 Module.WriteArchive 中持久化（OriginRoleId/TargetRoleId/IsActive）。不切 role，不投递信号。
    /// </summary>
    public void Archive()
    {
        // 无操作--Module.WriteArchive 已覆盖全部持久化状态。
    }

    /// <summary>唤醒--内部委托无 ChildArchiveId，唤醒语义待后续。</summary>
    public Task ReactivateAsync(DelegationHandle newHandle, string mode, string? content)
    {
        throw new NotSupportedException("内部委托后端不支持唤醒（无子 Agent 存档）");
    }

    /// <summary>
    /// 读档重建--从存档恢复后端状态。
    /// 重建 contextModule 的 BackendModule 引用 + 按 IsActive 决定切回原 role 或返回已存汇报。
    /// </summary>
    public Task RestoreAsync(DelegationHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        // 重建 contextModule 的 BackendModule 引用（运行时对象不存档）
        var contextModule = Owner.GetModules<InternalDelegationContextModule>()
            .FirstOrDefault(m => m.StoredDelegationId == Module.DelegationId);
        contextModule?.SetBackendModule(Module);

        if (Module.IsActive)
        {
            // 执行中归档（当前 role=目标 role）-> 切回原 role + 清理 contextModule + SetReport(Failure)
            Module.IsActive = false;
            CleanupContextModule(contextModule);
            CleanupBackendModule();

            if (!string.IsNullOrEmpty(Module.OriginRoleId))
                Owner.AgentFlow?.PostSignal(new RoleSwitchSignal(Module.OriginRoleId));

            Module.WriteReport("Failure",
                """{"error":"internal_delegation_interrupted","summary":"内部委托因运行时中断未完成"}""");
            handle.SetReport(new Report("Failure", Module.ReportJson!));
        }
        else
        {
            // 已完成汇报归档 -> 无需切 role
            if (Module.HasReport)
                handle.SetReport(new Report(Module.ReportTypeId ?? "Success", Module.ReportJson ?? "{}"));
            else
            {
                Module.WriteReport("Failure",
                    """{"error":"internal_delegation_no_report","summary":"内部委托无汇报"}""");
                handle.SetReport(new Report("Failure", Module.ReportJson!));
            }
        }

        return Task.CompletedTask;
    }

    // ═══════════════════════════════════════════
    //  内部方法
    // ═══════════════════════════════════════════

    /// <summary>移除 contextModule（注销贡献者 + 从容器移除）。Owner 已销毁时安全跳过。</summary>
    private void CleanupContextModule(InternalDelegationContextModule? contextModule)
    {
        if (contextModule is null || Owner.IsDestroyed)
            return;

        try
        {
            Owner.ContextManager?.UnregisterContributor(contextModule);
            Owner.ToolRegistry?.UnregisterVisibilityContributor(contextModule);
            Owner.RemoveModule(contextModule);
        }
        catch
        {
            // 清理失败不阻塞
        }
    }

    /// <summary>
    /// 注销后端模块的上下文贡献 + 工具可见性贡献。
    /// 内部委托完成后，后端模块的 Build() 会因 HasReport=true 持续向 delegation section 注入汇报，
    /// 导致压缩汇报泄漏到其他阶段。注销后阻止注入。
    /// 模块仍保留在 DelegationHandlerModule._backends 中供归档使用，不从容器移除。
    /// </summary>
    private void CleanupBackendModule()
    {
        if (Owner.IsDestroyed)
            return;

        try
        {
            Owner.ContextManager?.UnregisterContributor(Module);
            Owner.ToolRegistry?.UnregisterVisibilityContributor(Module);
        }
        catch
        {
            // 清理失败不阻塞
        }
    }

    /// <summary>从 delegationJson 中解析 originRoleId 字段。无此字段时返回 null。</summary>
    private static string? TryExtractOriginRoleId(string? delegationJson)
    {
        if (string.IsNullOrWhiteSpace(delegationJson)) return null;
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(delegationJson);
            var value = node?["originRoleId"]?.GetValue<string>();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch
        {
            return null;
        }
    }
}
