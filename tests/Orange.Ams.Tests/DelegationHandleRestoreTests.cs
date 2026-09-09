using System.Reflection;
using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Handles;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 委托能力修复测试（2026-08-16，需求 R10/R11/R12，实现 S19/S20/S22）。
/// 覆盖：主 agent 读档元数据恢复（R11）、门户贡献汇报+句柄元数据（R10）、
/// 可归档运行态判定依赖的 AT 句柄树语义（R12）。
/// </summary>
public class DelegationHandleRestoreTests : IDisposable
{
    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    // ═══════════════════════════════════════════
    //  R11: 主 agent 读档恢复句柄元数据（S19）
    // ═══════════════════════════════════════════

    [Fact]
    public void LoadMainAgentHandleMetadata_RestoresChildMetadataToArchiveManager()
    {
        var store = new InMemoryArchiveStore();
        var mainAgentId = Guid.NewGuid();
        var childAgentId = Guid.NewGuid();

        // 构造主 agent 存档，含 HandleMetadata 条目（子句柄元数据）
        var handleMeta = new AgentArchiveMetadata
        {
            HandleId = "delegation-1",
            ParentHandleId = "root-agent",
            TargetAgentId = childAgentId,
            DelegationTypeId = "CodeImplementation",
            ChildArchiveId = $"{childAgentId}#3",
        };
        var modules = new JsonArray
        {
            new JsonObject
            {
                ["typeName"] = ArchiveSystem.HandleMetadataTypeName,
                ["data"] = new JsonObject
                {
                    ["metadata"] = ArchiveManager.SerializeList(new[] { handleMeta }),
                },
            },
        };
        var archiveData = new JsonObject
        {
            ["archiveId"] = $"{mainAgentId}#1",
            ["agentId"] = mainAgentId.ToString(),
            ["version"] = 1,
            ["modules"] = modules,
        };
        var archiveId = store.Save(mainAgentId, 1, archiveData);

        // 模拟新 AT 的 ArchiveManager（读档后创建，初始为空）
        var archiveManager = new ArchiveManager(store);

        // 调用恢复辅助
        ArchiveSystem.LoadMainAgentHandleMetadata(store, archiveId, archiveManager);

        // 断言：root-agent 下的子句柄元数据已恢复
        var children = archiveManager.GetChildren("root-agent");
        Assert.Single(children);
        Assert.Equal("delegation-1", children[0].HandleId);
        Assert.Equal(childAgentId, children[0].TargetAgentId);
        Assert.Equal("CodeImplementation", children[0].DelegationTypeId);
        Assert.Equal($"{childAgentId}#3", children[0].ChildArchiveId);
    }

    // ═══════════════════════════════════════════
    //  R10: 门户贡献汇报 + 句柄元数据（S20）
    // ═══════════════════════════════════════════

    [Fact]
    public void DelegationHandlerModule_Build_ContributesReportAndHandleMetadata()
    {
        var parent = TestAgentFactory.Create();
        var child = TestAgentFactory.Create();

        // 子 agent 注册 DelegationModule 并提交汇报（运行时 HasReport 保留，用于流程终止判定）
        var linkedCts = new CancellationTokenSource();
        var delModule = new DelegationModule("delegation-1", "CodeImplementation", "实现 X", linkedCts, parent.Id);
        delModule.Register(child);
        child.ContextManager!.RegisterContributor(delModule);
        delModule.WriteReport("Success", """{"status":"done","summary":"已完成"}""");

        // 父 AT 登记子句柄元数据（含汇报列表——读档重审 2026-08-22：汇报权威在父侧元数据）
        var archiveManager = parent.AgentTask!.ArchiveManager;
        archiveManager.Register(new AgentArchiveMetadata
        {
            HandleId = "delegation-1",
            ParentHandleId = parent.MainHandle!.HandleId,
            TargetAgentId = child.Id,
            DelegationTypeId = "CodeImplementation",
            ChildArchiveId = $"{child.Id}#3",
            Reports = new List<ReportEntry>
            {
                new ReportEntry { ReportTypeId = "Success", ReportJson = """{"status":"done","summary":"已完成"}""", OwnerRoleId = child.Role?.RoleId },
            },
        });

        // 构造活跃委托句柄（句柄指向子 agent，挂父主句柄下）
        var handle = parent.AgentTask.CreateAgentHandle(parent.MainHandle, "delegation-1", null);
        handle.SetTargetAgent(child);

        var handler = parent.DelegationHandler!;
        var operations = handler.Build(new ContextOperationContainer(), new BuildContext());

        // 断言 1：delegation section 注入汇报条目（tag="delegation-report"）
        var reports = operations.Operations
            .OfType<InjectOperation>()
            .Where(op => op.Section == "delegation" && op.Entry is ContextInjectionEntry { Tag: "delegation-report" })
            .ToList();
        Assert.Single(reports);
        var reportEntry = (ContextInjectionEntry)reports[0].Entry;
        Assert.Contains("委托类型: CodeImplementation", reportEntry.Record.Content);
        Assert.Contains("已完成", reportEntry.Record.Content);
        Assert.Contains($"{child.Id}#3", reportEntry.Record.Content); // 归档 ID + 唤醒提示

        // 断言 2：delegation section 注入句柄元数据一览
        var handleMetaOps = operations.Operations
            .OfType<InjectOperation>()
            .Where(op => op.Section == "delegation" && op.Entry is ContextInjectionEntry { Tag: "" })
            .ToList();
        Assert.Single(handleMetaOps);
        var metaEntry = (ContextInjectionEntry)handleMetaOps[0].Entry;
        Assert.Contains("子 Agent 句柄一览", metaEntry.Record.Content);
        Assert.Contains("CodeImplementation", metaEntry.Record.Content);
        Assert.Contains($"{child.Id}#3", metaEntry.Record.Content);

        linkedCts.Dispose();
    }

    // ═══════════════════════════════════════════
    //  R12: 可归档运行态判定依赖的 AT 句柄树语义（S21）
    //  AvaloniaBridgeModule.ComputeCanStop 经 AT 句柄树字典判定
    //  "无活跃子 agent 句柄 + Running"，本测试验证该依赖的句柄树语义。
    // ═══════════════════════════════════════════

    [Fact]
    public void ComputeCanStop_Dependency_NoChildHandle_NonIdle_IsStoppable()
    {
        var agent = TestAgentFactory.Create();

        // 无活跃子 agent 句柄
        var hasChildAgentHandle = agent.AgentTask is not null
            && agent.MainHandle is not null
            && agent.AgentTask.Handles.GetChildren<AgentHandle>(agent.MainHandle).Count > 0;

        // 可归档运行态判定（2026-08-16 修复）：非空闲（Running / WaitingLayer）即可停止——
        // 子 agent 执行工具等待时是 WaitingLayer（ADR 0026），仅判 Running 会漏掉。
        Assert.False(hasChildAgentHandle);
        Assert.True(ComputeEquivalentCanStop(hasChildAgentHandle, nonIdle: true));
        Assert.True(ComputeEquivalentCanStop(hasChildAgentHandle, nonIdle: true));
        Assert.False(ComputeEquivalentCanStop(hasChildAgentHandle, nonIdle: false));
    }

    [Fact]
    public void ComputeCanStop_Dependency_WithChildHandle_IsNotStoppable()
    {
        var parent = TestAgentFactory.Create();
        var child = TestAgentFactory.Create();

        // 构造活跃子 agent 句柄（挂父主句柄下）
        var handle = parent.AgentTask!.CreateAgentHandle(parent.MainHandle!, "delegation-child", null);
        handle.SetTargetAgent(child);

        // 有活跃子 agent 句柄 → 不可停止（无论 FlowState 为何）
        var hasChildAgentHandle = parent.AgentTask.Handles.GetChildren<AgentHandle>(parent.MainHandle!).Count > 0;
        Assert.True(hasChildAgentHandle);
        Assert.False(ComputeEquivalentCanStop(hasChildAgentHandle, nonIdle: true));
        Assert.False(ComputeEquivalentCanStop(hasChildAgentHandle, nonIdle: true));
    }

    // ═══════════════════════════════════════════
    //  R10 二次回炉修复（2026-08-16 晚）：经注册管线的验收
    //  上轮测试直调 handler.Build() 绕过注册管线（假完成根因），
    //  此处补真实链路断言：Agent 构造注册门户 + 贡献者管线产出含句柄元数据。
    // ═══════════════════════════════════════════

    [Fact]
    public void AgentConstructor_RegistersDelegationHandler_AsContextContributor()
    {
        var parent = TestAgentFactory.Create();
        Assert.Contains(parent.ContextManager!.GetContributors(), c => c is DelegationHandlerModule);
    }

    [Fact]
    public void ContextBuildPipeline_ContributesReportAndHandleMetadata_ThroughRealRegistration()
    {
        var parent = TestAgentFactory.Create();
        var child = TestAgentFactory.Create();

        // 子 agent 注册 DelegationModule 并提交汇报（运行时 HasReport 保留，用于流程终止判定）
        var linkedCts = new CancellationTokenSource();
        var delModule = new DelegationModule("delegation-pipe", "CodeImplementation", "实现 Y", linkedCts, parent.Id);
        delModule.Register(child);
        child.ContextManager!.RegisterContributor(delModule);
        delModule.WriteReport("Success", """{"status":"done"}""");

        // 父 AT 登记子句柄元数据（含汇报列表——读档重审 2026-08-22：汇报权威在父侧元数据）+ 挂活跃委托句柄
        parent.AgentTask!.ArchiveManager.Register(new AgentArchiveMetadata
        {
            HandleId = "delegation-pipe",
            ParentHandleId = parent.MainHandle!.HandleId,
            TargetAgentId = child.Id,
            DelegationTypeId = "CodeImplementation",
            ChildArchiveId = $"{child.Id}#3",
            Reports = new List<ReportEntry>
            {
                new ReportEntry { ReportTypeId = "Success", ReportJson = """{"status":"done"}""", OwnerRoleId = child.Role?.RoleId },
            },
        });
        var handle = parent.AgentTask.CreateAgentHandle(parent.MainHandle, "delegation-pipe", null);
        handle.SetTargetAgent(child);

        // 经真实注册管线构建（仿 ContextBuildSystem.Execute 的 Build 段：真实注册表 + 优先级排序 + 链式 Build）
        var operations = new ContextOperationContainer();
        var buildContext = new BuildContext();
        var contributors = parent.ContextManager!.GetContributors()
            .Select(m => (Module: m,
                Priority: m.GetType().GetCustomAttribute<ContextContributorAttribute>()?.Priority ?? int.MaxValue))
            .OrderBy(x => x.Priority)
            .Select(x => x.Module);
        foreach (var contributor in contributors)
            operations = contributor.Build(operations, buildContext);

        // delegation section 出现服务类汇报条目 + 句柄元数据一览
        var delegationOps = operations.Operations
            .OfType<InjectOperation>()
            .Where(op => op.Section == "delegation")
            .ToList();
        Assert.Contains(delegationOps, op => op.Entry is ContextInjectionEntry { Tag: "delegation-report" });
        Assert.Contains(delegationOps, op =>
            ((ContextInjectionEntry)op.Entry).Record.Content.Contains("子 Agent 句柄一览"));
        Assert.Contains(delegationOps, op =>
            ((ContextInjectionEntry)op.Entry).Record.Content.Contains($"{child.Id}#3"));

        linkedCts.Dispose();
    }

    /// <summary>ComputeCanStop 的等价判定（AvaloniaBridgeModule 内联逻辑的镜像，供测试断言语义）。</summary>
    private static bool ComputeEquivalentCanStop(bool hasChildAgentHandle, bool nonIdle)
        => !hasChildAgentHandle && nonIdle;

    // ═══════════════════════════════════════════
    //  中止过快修复（2026-08-16）：服务级取消源 ServiceCts 传播
    // ═══════════════════════════════════════════

    [Fact]
    public async Task Abort_CancelsServiceCts_PropagatesToLinkedCts()
    {
        var parent = TestAgentFactory.Create();
        var request = new DelegationRequest { DelegationJson = "{}" };
        var service = new SubAgentDelegationService(
            parent, "delegation-abort", "CodeImplementation",
            boundRoleId: "CodeImplementationRole",
            delegationConfigs: null,
            request);

        // 中止过快场景：服务已创建（ServiceCts 可取消），但 LinkedCts 尚未创建（ExecuteAsync 编排中）
        Assert.False(service.ServiceCts.IsCancellationRequested);

        // Abort()：即使 LinkedCts 为 null，ServiceCts 也取消
        service.Abort();

        Assert.True(service.ServiceCts.IsCancellationRequested);

        // 后续创建 linkedCts 时（从 ServiceCts 链接）立即处于取消态——传播到子 agent 流程取消
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(service.ServiceCts.Token);
        Assert.True(linkedCts.IsCancellationRequested);
        await Task.CompletedTask;
    }
}
