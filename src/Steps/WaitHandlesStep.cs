using System.Text.Json.Nodes;

using Orange.Ams;
using Orange.Ams.Handles;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams.Steps;

/// <summary>句柄等待步骤（需求 R13 步骤 5）——等待本轮活跃句柄名单完成（tool 等 Completion；agent 按主/子分流，P4/QI14a）。</summary>
public sealed class WaitHandlesStep : Step
{
    public WaitHandlesStep(Agent owner) : base(owner) { }

    /// <summary>自身等待 CTS（Stop 取消用，让 WhenAny 受控退出；RunAsync 结束清空）。</summary>
    private CancellationTokenSource? _waitCts;

    public override async Task<StepResult> RunAsync(CancellationToken ct)
    {
        var toolHandles = Owner.AgentFlow!.ActiveToolHandles;
        var agentHandles = Owner.AgentFlow!.ActiveAgentHandles;

        // Completion 统一呈现，不感知类型差异（Q5c-3）：tool 等 TCS、agent 等汇报，差异封装在句柄内
        var toolTasks = toolHandles.Select(h => h.Completion).ToArray();
        var agentTasks = agentHandles.Select(h => h.Completion).ToArray();

        _waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var waitCts = _waitCts;
        try
        {
            // 主/子分流等待（语义同前），外包 WhenAny 监听自身等待 CTS：Stop 取消 → 受控退出（OCE 传播给执行者）
            Task waitTask;
            if (Owner.IsMainAgent)
            {
                // 主 agent（R7 委托异步化）：只等 tool 句柄（WhenAll，保证 tool_result 完整）。
                // agent 句柄不在此等待——异步汇报交给 WaitInputStep 空闲态 WhenAny（GetActiveAgentHandleCompletions）。
                // 若在此 WhenAny(agentTasks) 会卡住：SubmitDelegation 同步返回后子 agent 长时间不汇报，主 agent 无法回空闲态。
                waitTask = toolTasks.Length > 0 ? Task.WhenAll(toolTasks) : Task.CompletedTask;
            }
            else
            {
                // 子 agent：阻塞——等所有句柄（tool+agent）完成才继续
                var all = toolTasks.Concat(agentTasks).ToArray();
                waitTask = all.Length > 0 ? Task.WhenAll(all) : Task.CompletedTask;
            }

            var cancelTask = Task.Delay(Timeout.InfiniteTimeSpan, waitCts.Token);
            var completed = await Task.WhenAny(waitTask, cancelTask).ConfigureAwait(false);
            if (completed == cancelTask)
                waitCts.Token.ThrowIfCancellationRequested(); // Stop：传播 OCE（执行者 StopPending 分支拦截）
            await waitTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (waitCts.Token.IsCancellationRequested)
        {
            throw; // Stop 主动取消自身等待：传播 OCE（区别于句柄超时异常）
        }
        catch (Exception ex)
        {
            // QI11=a：吞异常继续——TCS 语义是"工具/委托执行完成信号"，正常错误已走 SetResult（转 ToolResult.Error/Timeout 写入记录）；
            // SetException 仅写记录层的代码 bug（极少数），不应把 agent 打回空闲态丢弃上下文。
            System.Diagnostics.Debug.WriteLine(
                $"[WaitHandlesStep] 句柄等待出现异常（视为句柄已结束，继续构建上下文）: {ex}");
        }
        finally
        {
            _waitCts = null;
        }

        // 移除已完成的句柄（主 agent 未完成的 agent 句柄保留，供后续挂起步骤唤醒）
        Owner.AgentFlow!.PruneCompletedHandles();

        // 问题2 修复：临时父 AnswerComplete 后直接回 WaitInput（等下一个提问），不发起
        // BuildContext→Request→Parse 收尾轮。步骤机模型下工具执行后固定走收尾轮，而收尾轮的
        // 纯文本会被 D2 门控（第二次 AskQuestion 已覆盖 AnswerSignal 为未完成）误判强制重试，
        // 叠加 GrillAnswererRole「M1 禁止纯文本」使临时父反复调工具陷入循环，无法回到空闲处理
        // 下一次提问，最终 monitor 取消信号 → AskQuestion 超时。
        if (Owner.GetModule<GrillAnswererModule>() is { AnswerSignal: { } answerSig } && answerSig.Task.IsCompleted)
            return StepResult.Next(StepIds.WaitInput);

        // 委托完成终止判定（2026-08-19，grill 验收通过修复）：
        // 子 agent 已提交汇报（SubmitReport 多 agent 路径 / grill 验收者 AcceptAndReport 原样确认）→ 委托已结束，
        // 直接 Terminated 投 Idle 退出，不进入 BuildContext→Request 收尾轮空跑。
        // 空跑会使 childRunTask 延迟完成 → ArchiveChild/SetReportFromChild 延迟 → 父上下文汇报注入缺失
        // （只注入文档位置提示，R2）。Rejected 路径不写汇报（HasReport=false）→ 不终止，正常恢复流程。
        // 2026-08-24 主 agent 间委托：主 agent 持多委托容器（DelegationModule）且 SubmitReport 不终止自身（R7），
        // 故 HasReport 终止判定仅对子 agent 生效；主 agent 提交汇报后回 WaitInput 空闲继续服务。
        if (!Owner.IsMainAgent && Owner.GetModule<DelegationModule>() is { HasReport: true })
            return StepResult.Done;

        return StepResult.Next(StepIds.BuildContext);
    }

    /// <inheritdoc />
    /// <remarks>暂停 = 停止等待（句柄仍在跑），由门户记录挂起区 + 步骤级 CTS 取消唤醒。</remarks>
    public override void Pause() { }

    /// <inheritdoc />
    /// <remarks>
    /// 停止（阶段 4 G1）：
    /// ① 取消活跃 tool 句柄（中断工具执行）；
    /// ② 活跃 tool/agent 元数据登记（入自动激活列表，与 Archive 同一套登记逻辑）；
    /// ③ 取消自身等待 CTS（让 RunAsync 的 WhenAny 受控退出）。
    /// PrestopAsync 用基类默认：等句柄自然完成后停驻（无损失）。
    /// </remarks>
    public override void Stop()
    {
        var flow = Owner.AgentFlow!;

        // ① 取消活跃 tool 句柄（中断工具执行）
        foreach (var h in flow.ActiveToolHandles)
            h.CancellationSource?.Cancel();

        // ② 入自动激活列表（与 Archive 同一套登记逻辑）
        RegisterActiveMetas();

        // ③ 取消自身等待 CTS（让 RunAsync 的 WhenAny 受控退出）
        _waitCts?.Cancel();
    }

    /// <inheritdoc />
    /// <remarks>归档 = 写活跃句柄名单（tool+agent，即该 agent 自动激活列表来源）——
    /// tool 元数据写入 ToolRegistryModule、agent 元数据写入 ArchiveManager，供 BuildSnapshot 聚合。</remarks>
    public override void Archive(ArchiveWriter writer)
    {
        var flow = Owner.AgentFlow!;
        RegisterActiveMetas();

        var toolIds = new JsonArray();
        foreach (var h in flow.ActiveToolHandles)
            toolIds.Add(h.ToolCallId);
        writer.Write("pendingToolIds", toolIds);

        var agentIds = new JsonArray();
        foreach (var h in flow.ActiveAgentHandles)
            agentIds.Add(h.HandleId);
        writer.Write("pendingAgentIds", agentIds);
    }

    /// <inheritdoc />
    /// <remarks>
    /// 子句柄汇报到达（推模式）——子 agent 等待句柄时被调用；本步骤用 WhenAll 等句柄 Completion 已自动感知完成，
    /// 故无需额外唤醒（空实现）。仅作「汇报显式通知父 agent」的统一入口语义占位。
    /// </remarks>
    public override void OnChildReport() { }

    /// <summary>活跃 tool 元数据登记 ToolRegistryModule、活跃 agent 元数据登记 ArchiveManager（入自动激活列表，Stop/Archive 共用）。</summary>
    private void RegisterActiveMetas()
    {
        var flow = Owner.AgentFlow!;
        var archiveManager = Owner.AgentTask?.ArchiveManager;

        foreach (var h in flow.ActiveToolHandles)
        {
            h.ToolRegistry?.RecordToolArchive(new ToolArchiveMetadata
            {
                ToolCallId = h.ToolCallId,
                FunctionName = h.FunctionName,
                ArgumentsJson = h.ArgumentsJson,
                Timeout = h.Timeout,
                Layer = h.Layer,
                OwnerEntryBuildId = h.OwnerEntry.BuildId,
            });
        }

        if (archiveManager is not null)
        {
            foreach (var h in flow.ActiveAgentHandles)
            {
                var existing = archiveManager.Find(h.HandleId);
                archiveManager.Register(new AgentArchiveMetadata
                {
                    HandleId = h.HandleId,
                    ParentHandleId = existing?.ParentHandleId ?? Owner.MainHandle?.HandleId,
                    TargetAgentId = h.TargetAgentId,
                    Intent = existing?.Intent ?? ArchiveIntent.StopTerminate,
                    PendingUserInput = existing?.PendingUserInput,
                    ConversationBoundary = existing?.ConversationBoundary ?? 0,
                    Purpose = existing?.Purpose,
                    DelegationTypeId = existing?.DelegationTypeId,
                    ChildArchiveId = existing?.ChildArchiveId,
                    Reports = existing?.Reports ?? new(),
                });
            }
        }
    }
}
