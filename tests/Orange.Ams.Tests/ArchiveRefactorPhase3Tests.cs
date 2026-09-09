using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Handles;
using Orange.Ams.Serialization;
using Orange.Ams.Steps;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 归档重构阶段 3 新增测试（I12 八组，2026-08-18）：
/// ① 六方法签名契约；② 归档调用链白名单；③ 全局 prestop/stop 编排；④ 暂停/恢复门户；
/// ⑤ abort 中止门户；⑥ AT 快照序列化/反序列化往返；⑦ 读档恢复闭环四映射；⑧ 单 agent 归档父侧通知（元数据透传）。
/// 覆盖阶段 1/2 交付的新契约（S1-S8），阶段 3 删除旧代码后回归守护。
/// </summary>
public class ArchiveRefactorPhase3Tests
{
    // ═══════════════════════════════════════════
    //  ① 六方法签名契约（S1：IStep 六方法 Stop/PrestopAsync/Pause/Resume/Archive/AbortAsync）
    // ═══════════════════════════════════════════

    [Fact]
    public async Task 六方法契约_IStep含六方法且Step基类可覆写()
    {
        var agent = TestAgentFactory.Create();

        // 断言 IStep 六个控制方法存在（编译期契约；运行时用匿名实现验证可覆写）
        var methodNames = typeof(IStep).GetMethods().Select(m => m.Name).ToHashSet();
        foreach (var name in new[] { "Stop", "PrestopAsync", "Pause", "Resume", "Archive", "AbortAsync" })
            Assert.Contains(name, methodNames);

        // Step 基类默认实现可调用（无抛异常）
        var step = new ProbeStep(agent);
        step.Stop();
        step.Pause();
        step.Resume();
        step.Archive(new ArchiveWriter());
        var result = await step.AbortAsync();
        Assert.Equal(StepIds.WaitInput, result.NextStepId);
    }

    private sealed class ProbeStep : Step
    {
        public ProbeStep(Agent owner) : base(owner) { }
        public override Task<StepResult> RunAsync(CancellationToken ct)
            => Task.FromResult(StepResult.Next(StepIds.WaitInput));
    }

    // ═══════════════════════════════════════════
    //  ② 归档调用链白名单（I2-a：ArchiveCurrentStep 的 [CallerMemberName] 校验）
    // ═══════════════════════════════════════════

    [Fact]
    public void 归档调用链_白名单方法正常_非白名单抛异常()
    {
        var agent = TestAgentFactory.Create();
        var flow = agent.AgentFlow!;

        // 非白名单：直接调 internal ArchiveCurrentStep（[CallerMemberName]=测试方法名，不在白名单）→ 抛异常
        Assert.Throws<InvalidOperationException>(() => flow.ArchiveCurrentStep(new ArchiveWriter()));

        // 白名单成员（经公开入口 TriggerGlobalArchive → Handle.Archive，caller="Archive"）正常不抛
        var writer = new ArchiveWriter();
        agent.AgentTask!.TriggerGlobalArchive(writer);
    }

    [Fact]
    public void 归档调用链_单agent归档_元数据含StepId()
    {
        var agent = TestAgentFactory.Create();
        var flow = agent.AgentFlow!;
        // 注入初始步骤（WaitInput）使 CurrentStep 非 null——步骤位置写入元数据
        flow.FlowSystem!.SetInitialStep(StepIds.WaitInput);

        var writer = new ArchiveWriter();
        agent.AgentTask!.TriggerSingleArchive(agent.AgentTask.RootHandle, writer);

        var meta = agent.AgentTask.ArchiveManager.Find("root-agent");
        Assert.NotNull(meta);
        Assert.Equal("root-agent", meta!.HandleId);
        Assert.Equal(StepIds.WaitInput, meta.StepId);
    }

    // ═══════════════════════════════════════════
    //  ③ 全局 prestop/stop 编排（I11-a：AT PrestopAll/StopAll 先子后父 DFS）
    // ═══════════════════════════════════════════

    [Fact]
    public async Task 全局prestop_沿句柄树DFS_无异常()
    {
        var agent = TestAgentFactory.Create();
        var task = agent.AgentTask!;

        // 建子 agent 句柄 + tool 句柄（句柄树展开）
        var parent = task.RootHandle;
        var childHandle = task.CreateAgentHandle(parent, "delegation-1");
        childHandle.SetTargetAgentId(Guid.NewGuid());
        task.CreateToolHandle(parent, "tc-1", "echo", "{}", new ParseResultEntry("build-1"), TimeSpan.FromSeconds(5));

        await task.PrestopAll(); // 先子后父，仅 agent 句柄；无步骤运行时 no-op

        // 句柄仍存活（prestop 无损失，未销毁）
        Assert.NotNull(task.Handles.GetChildren<AgentHandle>(parent));
    }

    [Fact]
    public void 全局stop_沿句柄树DFS_无异常()
    {
        var agent = TestAgentFactory.Create();
        var task = agent.AgentTask!;

        var parent = task.RootHandle;
        var childHandle = task.CreateAgentHandle(parent, "delegation-1");
        childHandle.SetTargetAgentId(Guid.NewGuid());

        task.StopAll(); // 同步有损失版

        Assert.NotNull(task.Handles.GetChildren<AgentHandle>(parent));
    }

    // ═══════════════════════════════════════════
    //  ④ 暂停/恢复门户（I5-a：PauseCurrentStep/ResumeCurrentStep + PausedStep）
    // ═══════════════════════════════════════════

    [Fact]
    public void 暂停门户_无运行步骤时noop_不抛异常()
    {
        var agent = TestAgentFactory.Create();
        var flow = agent.AgentFlow!;

        flow.PauseCurrentStep();  // FlowSystem 未 RunAsync，CurrentStep null → no-op
        flow.ResumeCurrentStep(); // 无 PausedStep → no-op
    }

    // ═══════════════════════════════════════════
    //  ⑤ abort 中止门户（I6-a：AbortCurrentStepAsync）
    // ═══════════════════════════════════════════

    [Fact]
    public async Task 中止门户_无运行步骤时noop_不抛异常()
    {
        var agent = TestAgentFactory.Create();
        var flow = agent.AgentFlow!;

        await flow.AbortCurrentStepAsync(); // CurrentStep null → no-op
    }

    [Fact]
    public void 步骤stop门户_无运行步骤时noop_不抛异常()
    {
        var agent = TestAgentFactory.Create();
        var flow = agent.AgentFlow!;

        flow.StopCurrentStep();
    }

    [Fact]
    public async Task 步骤prestop门户_无运行步骤时noop_不抛异常()
    {
        var agent = TestAgentFactory.Create();
        var flow = agent.AgentFlow!;

        await flow.PrestopCurrentStepAsync();
    }

    // ═══════════════════════════════════════════
    //  ⑥ AT 快照序列化/反序列化往返（I7/I10-a：SerializeSnapshot/DeserializeSnapshot）
    // ═══════════════════════════════════════════

    [Fact]
    public void 快照序列化_往返无损()
    {
        var agent = TestAgentFactory.Create();
        var task = agent.AgentTask!;
        var childAgent = TestAgentFactory.Create();
        var childId = childAgent.Id;

        var childHandle = task.CreateAgentHandle(task.RootHandle, "delegation-1");
        childHandle.SetTargetAgentId(childId);
        task.ArchiveManager.Register(new AgentArchiveMetadata
        {
            HandleId = "delegation-1",
            ParentHandleId = "root-agent",
            TargetAgentId = childId,
            StepId = StepIds.BuildContext,
            Purpose = "实现需求",
            DelegationTypeId = "CodeImplementation",
            ChildArchiveId = $"{childId}#3",
        });

        var snapshot = task.ArchiveManager.BuildSnapshot(agent);
        var json = ArchiveManager.SerializeSnapshot(agent.Id, DateTime.UtcNow, snapshot);
        var (mainAgentId, archivedAt, nodes) = ArchiveManager.DeserializeSnapshot(json);

        Assert.Equal(agent.Id, mainAgentId);
        // "O" 格式 Z 后缀经 DateTime.TryParse 转本地时间——统一转 UTC 后比较
        Assert.True(archivedAt.ToUniversalTime() <= DateTime.UtcNow.AddMinutes(1));
        var node = Assert.Single(nodes);
        Assert.Equal("delegation-1", node.HandleId);
        Assert.Equal("root-agent", node.ParentHandleId);
        Assert.Equal(StepIds.BuildContext, node.StepId);
        Assert.Equal(childId, node.TargetAgentId);
        Assert.Equal("实现需求", node.Purpose);
        Assert.Equal("CodeImplementation", node.DelegationTypeId);
        Assert.Equal($"{childId}#3", node.ChildArchiveId);
    }

    [Fact]
    public void 快照序列化_句柄元数据往返_StepId与存档键一致()
    {
        var meta = new AgentArchiveMetadata
        {
            HandleId = "root-agent",
            TargetAgentId = null,
            StepId = StepIds.WaitInput,
            Intent = ArchiveIntent.StopTerminate,
            PendingUserInput = null,
            ConversationBoundary = 0,
        };

        var json = ArchiveManager.Serialize(meta);
        var back = ArchiveManager.Deserialize(json);

        Assert.Equal("root-agent", back.HandleId);
        Assert.Equal(StepIds.WaitInput, back.StepId);
        Assert.Equal(ArchiveIntent.StopTerminate, back.Intent);
        Assert.Null(back.PendingUserInput);
    }

    // ═══════════════════════════════════════════
    //  ⑦ 读档恢复闭环四映射（I8-a/Q20-a：RestoreFlowState 入口映射）
    // ═══════════════════════════════════════════

    [Theory]
    [InlineData(StepIds.WaitInput, StepIds.WaitInput)]
    [InlineData(StepIds.BuildContext, StepIds.BuildContext)]
    [InlineData(StepIds.Request, StepIds.BuildContext)]
    [InlineData(StepIds.Parse, StepIds.BuildContext)]
    [InlineData(StepIds.WaitHandles, StepIds.WaitHandles)]
    public void 恢复入口映射_四映射正确(string archivedStepId, string expectedEntry)
    {
        // 映射逻辑在 AgentHandle.MapRestoreEntry（private static）；经 RestoreFlowState 间接验证：
        // 根句柄 + 元数据 → 注入 SetInitialStep（FlowSystem.CurrentStep 类型断言）
        var agent = TestAgentFactory.Create();
        var task = agent.AgentTask!;
        var handle = task.RootHandle;
        var meta = new AgentArchiveMetadata
        {
            HandleId = "root-agent",
            TargetAgentId = agent.Id,
            StepId = archivedStepId,
        };

        // 触发 RestoreFlowState（internal 路径经 Restore）
        var restoreTask = handle.Restore(false, meta);
        Assert.True(restoreTask.IsCompletedSuccessfully); // 根句柄不激活后端，仅注入

        var flow = agent.AgentFlow!;
        var current = flow.FlowSystem!.CurrentStep;
        if (expectedEntry == StepIds.WaitInput)
            Assert.IsType<WaitInputStep>(current);
        else if (expectedEntry == StepIds.BuildContext)
            Assert.IsType<BuildContextStep>(current);
        else
            Assert.IsType<WaitHandlesStep>(current);
    }

    // ═══════════════════════════════════════════
    //  ⑧ 单 agent 归档父侧通知（元数据透传：父侧 ArchiveManager 可读子句柄 StepId）
    // ═══════════════════════════════════════════

    [Fact]
    public void 单agent归档_父侧元数据透传_StepId可读()
    {
        var parent = TestAgentFactory.Create();
        var task = parent.AgentTask!;
        var child = TestAgentFactory.Create();
        var childId = child.Id;

        var childHandle = task.CreateAgentHandle(task.RootHandle, "delegation-1");
        childHandle.SetTargetAgentId(childId);

        // 父侧 AT 归档管理器登记子句柄元数据（等同 AgentFlowModule.UpdateStepIdInMetadata 语义）
        task.ArchiveManager.Register(new AgentArchiveMetadata
        {
            HandleId = "delegation-1",
            ParentHandleId = task.RootHandle.HandleId,
            TargetAgentId = childId,
            StepId = StepIds.WaitHandles,
            DelegationTypeId = "CodeImplementation",
        });

        var childMeta = task.ArchiveManager.Find("delegation-1");
        Assert.NotNull(childMeta);
        Assert.Equal(StepIds.WaitHandles, childMeta!.StepId);
        Assert.Equal(childId, childMeta.TargetAgentId);

        // 父侧可枚举子句柄（句柄树 + 元数据同构）
        var children = task.ArchiveManager.GetChildren(task.RootHandle.HandleId);
        Assert.Contains(children, m => m.HandleId == "delegation-1");
    }
}
