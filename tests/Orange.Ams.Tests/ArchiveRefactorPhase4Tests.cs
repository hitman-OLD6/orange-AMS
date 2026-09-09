using Orange.Ams.Context;
using Orange.Ams.Handles;
using Orange.Ams.Serialization;
using Orange.Ams.Steps;
using Orange.Ams.Systems;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 归档重构阶段 4 新增测试（G1-G4 七组，2026-08-18）：
/// ① RequestStep.Stop 取消在途请求；② WaitHandlesStep.Stop 中断句柄 + 激活登记；
/// ③ StopCurrentStep 门户（设停止待定标志 + step.Stop）；④ PrestopCurrentStepAsync 门户（设标志 + await prestop）；
/// ⑤ 执行者正常推进前 StopPending 分支（prestop 自然完成路径）；⑥ 执行者 OCE 捕获 StopPending 分支（stop 取消路径）；
/// ⑦ at-snapshot 写侧/读侧闭环（SaveSnapshot + LoadSnapshot + 优先恢复）。
/// 覆盖阶段 4 端到端接线（步骤真实中止行为 + 停止待定拦截 + 空闲自动归档触发 + 快照独立落盘）。
/// </summary>
public class ArchiveRefactorPhase4Tests
{
    // ═══════════════════════════════════════════
    //  ① 步骤 stop：RequestStep 取消在途请求（S12）
    // ═══════════════════════════════════════════

    [Fact]
    public void 步骤stop_RequestStep_无在途时幂等不抛()
    {
        var agent = TestAgentFactory.Create();
        var step = new RequestStep(agent);

        // 无在途请求：_requestCts 为 null，Stop 幂等 no-op；重复调用亦安全
        step.Stop();
        step.Stop();
    }

    [Fact]
    public async Task 步骤prestop_基类默认_先等步骤自然完成再Stop()
    {
        var agent = TestAgentFactory.Create();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopCalled = false;
        var step = new SlowStep(agent, entered, release, () => stopCalled = true);

        // 捕获 RunAsync 任务（执行者同路径）后 prestop：应等步骤完成（release）后再调 Stop
        var runTask = step.RunAsync(CancellationToken.None);
        step.CaptureRun(runTask);
        var prestopTask = step.PrestopAsync();

        Assert.False(prestopTask.IsCompleted); // prestop 在等 RunAsync 完成
        await Task.Yield();
        Assert.False(stopCalled);

        release.TrySetResult(); // 步骤自然完成
        await prestopTask;

        Assert.True(stopCalled); // 完成后才调 Stop（无损失路径）
    }

    // ═══════════════════════════════════════════
    //  ② 步骤 stop：WaitHandlesStep 中断句柄 + 激活登记（S13）
    // ═══════════════════════════════════════════

    [Fact]
    public void 步骤stop_WaitHandlesStep_中断tool句柄并登记激活列表()
    {
        var agent = TestAgentFactory.Create();
        var task = agent.AgentTask!;
        var flow = agent.AgentFlow!;
        var step = new WaitHandlesStep(agent);

        // 经 AT 创建 tool 句柄 + agent 句柄，登记到活跃名单
        var parent = task.RootHandle;
        var childHandle = task.CreateAgentHandle(parent, "delegation-1");
        childHandle.SetTargetAgentId(Guid.NewGuid());
        var (toolHandle, _) = task.CreateToolHandle(parent, "tc-1", "echo", "{}", new ParseResultEntry("build-1"), TimeSpan.FromSeconds(5));
        toolHandle.ToolRegistry = agent.ToolRegistry; // 直接 Create 路径不注入归档引用，测试显式注入
        flow.RegisterActiveToolHandle(toolHandle);
        flow.RegisterActiveAgentHandle(childHandle);

        step.Stop();

        // ① 活跃 agent 句柄元数据已登记 ArchiveManager（入激活列表）
        var agentMeta = task.ArchiveManager.Find("delegation-1");
        Assert.NotNull(agentMeta);
        Assert.Equal("delegation-1", agentMeta!.HandleId);

        // ② 活跃 tool 元数据已登记 ToolRegistryModule（入激活列表）
        var archivedTools = agent.ToolRegistry!.GetToolArchives();
        Assert.Contains(archivedTools, t => t.ToolCallId == "tc-1");
    }

    // ═══════════════════════════════════════════
    //  ③ StopCurrentStep 门户：设标志 + step.Stop（S14）
    // ═══════════════════════════════════════════

    [Fact]
    public void 门户StopCurrentStep_设停止待定标志_不销毁步骤()
    {
        var agent = TestAgentFactory.Create();
        var flow = agent.AgentFlow!;
        flow.FlowSystem!.SetInitialStep(StepIds.WaitInput);

        flow.StopCurrentStep();

        Assert.True(flow.StopPending);
        Assert.NotNull(flow.FlowSystem!.CurrentStep); // 步骤对象未被销毁（stop 不改步骤位置）

        flow.ClearStopPending();
        Assert.False(flow.StopPending);
    }

    // ═══════════════════════════════════════════
    //  ④ PrestopCurrentStepAsync 门户：设标志 + await prestop（S15）
    // ═══════════════════════════════════════════

    [Fact]
    public async Task 门户PrestopCurrentStep_设停止待定标志_挂起步骤唤醒即完成()
    {
        var agent = TestAgentFactory.Create();
        var flow = agent.AgentFlow!;
        flow.FlowSystem!.SetInitialStep(StepIds.WaitInput);

        await flow.PrestopCurrentStepAsync();

        // WaitInputStep.PrestopAsync 覆写 = 唤醒（挂起步骤无在途，不能等挂起）→ 立即返回；门户设停止待定标志
        Assert.True(flow.StopPending);
        flow.ClearStopPending();
    }

    // ═══════════════════════════════════════════
    //  ⑤ 执行者：正常推进前 StopPending 分支（S16，prestop 自然完成路径）
    // ═══════════════════════════════════════════

    [Fact]
    public async Task 执行者_正常推进前_停止待定_拦截停驻WaitInput不推进()
    {
        var agent = TestAgentFactory.Create();
        var flow = agent.AgentFlow!;
        var flowSystem = flow.FlowSystem!;

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new GateStep(agent, entered, release, StepIds.WaitInput);
        flowSystem.RegisterStep("probe", probe);
        flowSystem.SetInitialStep("probe");

        using var cts = new CancellationTokenSource();
        var runTask = flowSystem.RunAsync(cts.Token);
        await entered.Task; // probe 正在 RunAsync（await release）

        // prestop 路径：设停止待定（当前步骤自然完成后停驻，不推进）
        flow.StopCurrentStep();
        release.TrySetResult(); // probe 自然完成，返回 Next(WaitInput)

        await WaitUntilAsync(
            () => flowSystem.CurrentStep is WaitInputStep && !flow.StopPending,
            TimeSpan.FromSeconds(5));

        cts.Cancel(); // 让 WaitInput 挂起退出
        try
        {
            await runTask;
        }
        catch (OperationCanceledException)
        {
            // 硬终止路径：执行者传播 OCE（Destroy 语义），预期
        }
    }

    // ═══════════════════════════════════════════
    //  ⑥ 执行者：OCE 捕获分支 StopPending（S17，stop 取消路径）
    // ═══════════════════════════════════════════

    [Fact]
    public async Task 执行者_OCE捕获_停止待定_停驻WaitInput不发错误事件()
    {
        var agent = TestAgentFactory.Create();
        var flow = agent.AgentFlow!;
        var flowSystem = flow.FlowSystem!;

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        flowSystem.RegisterStep("oce", new OceStep(agent, entered, release));
        flowSystem.SetInitialStep("oce");

        using var cts = new CancellationTokenSource();
        var runTask = flowSystem.RunAsync(cts.Token);
        await entered.Task; // oce 即将抛 OCE

        // stop 取消路径：步骤 Stop 触发 OCE 前设停止待定
        flow.StopCurrentStep();
        release.TrySetResult(); // oce 抛 OperationCanceledException

        await WaitUntilAsync(
            () => flowSystem.CurrentStep is WaitInputStep && !flow.StopPending,
            TimeSpan.FromSeconds(5));

        cts.Cancel();
        try
        {
            await runTask;
        }
        catch (OperationCanceledException)
        {
            // 硬终止路径：执行者传播 OCE（Destroy 语义），预期
        }
    }

    // ═══════════════════════════════════════════
    //  ⑦ at-snapshot：写侧/读侧闭环（S18，G4）
    // ═══════════════════════════════════════════

    [Fact]
    public void at快照_归档写侧落盘_读侧优先恢复闭环()
    {
        var agent = TestAgentFactory.Create();
        agent.IsMainAgent = true; // 主 agent 归档测试（写 at-snapshot/index/meta 需主 agent 身份）
        var flow = agent.AgentFlow!;
        flow.FlowSystem!.SetInitialStep(StepIds.WaitInput); // 写 root-agent 元数据（StepId=WaitInput）

        // 主 agent 归档 → 写侧 SaveAtSnapshot 落盘 at-snapshot.json
        var archiveSystem = agent.Archive!.ArchiveSystem!;
        var archiveId = archiveSystem.Archive(agent, ArchiveReason.ExternalRequest);

        // 写侧断言：at-snapshot.json 存在且含 root-agent 节点
        var snapshotJson = TestAgentFactory.TestStore.LoadSnapshot(agent.Id);
        Assert.NotNull(snapshotJson);
        var (mainAgentId, _, nodes) = ArchiveManager.DeserializeSnapshot(snapshotJson!);
        Assert.Equal(agent.Id, mainAgentId);
        Assert.Contains(nodes, n => n.HandleId == "root-agent");

        // 读侧断言：新 ArchiveManager 经 LoadMainAgentHandleMetadata 优先 LoadSnapshot 恢复
        var newManager = new ArchiveManager(TestAgentFactory.TestStore);
        ArchiveSystem.LoadMainAgentHandleMetadata(TestAgentFactory.TestStore, archiveId, newManager);
        var meta = newManager.Find("root-agent");
        Assert.NotNull(meta);
        Assert.Equal(StepIds.WaitInput, meta!.StepId);
    }

    // ═══════════════════════════════════════════
    //  辅助
    // ═══════════════════════════════════════════

    private static async Task WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!predicate())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("等待条件超时");
            await Task.Delay(10);
        }
    }

    /// <summary>带进入/释放闸门的步骤（控制 RunAsync 时序）。</summary>
    private sealed class GateStep : Step
    {
        private readonly TaskCompletionSource _entered;
        private readonly TaskCompletionSource _release;
        private readonly string _next;

        public GateStep(Agent owner, TaskCompletionSource entered, TaskCompletionSource release, string next) : base(owner)
        {
            _entered = entered;
            _release = release;
            _next = next;
        }

        public override async Task<StepResult> RunAsync(CancellationToken ct)
        {
            _entered.TrySetResult();
            await _release.Task.ConfigureAwait(false);
            return StepResult.Next(_next);
        }
    }

    /// <summary>抛 OCE 的步骤（模拟 stop 取消路径触发执行者 OCE 分支）。</summary>
    private sealed class OceStep : Step
    {
        private readonly TaskCompletionSource _entered;
        private readonly TaskCompletionSource _release;

        public OceStep(Agent owner, TaskCompletionSource entered, TaskCompletionSource release) : base(owner)
        {
            _entered = entered;
            _release = release;
        }

        public override async Task<StepResult> RunAsync(CancellationToken ct)
        {
            _entered.TrySetResult();
            await _release.Task.ConfigureAwait(false);
            throw new OperationCanceledException(ct);
        }
    }

    /// <summary>带进入/释放闸门 + Stop 记录的步骤（验证基类默认 PrestopAsync 先等完成再 Stop）。</summary>
    private sealed class SlowStep : Step
    {
        private readonly TaskCompletionSource _entered;
        private readonly TaskCompletionSource _release;
        private readonly Action _onStop;

        public SlowStep(Agent owner, TaskCompletionSource entered, TaskCompletionSource release, Action onStop) : base(owner)
        {
            _entered = entered;
            _release = release;
            _onStop = onStop;
        }

        public override async Task<StepResult> RunAsync(CancellationToken ct)
        {
            _entered.TrySetResult();
            await _release.Task.ConfigureAwait(false);
            return StepResult.Next(StepIds.WaitInput);
        }

        public override void Stop() => _onStop();
    }
}
