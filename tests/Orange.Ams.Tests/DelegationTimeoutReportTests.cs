using System.Reflection;

using Orange.Ams.Handles;
using Orange.Ams.Systems;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 超时没收宽限期兜底递交验证（2026-08-21，阶段6：句柄超时上移核心流程后重写）——
/// 场景：委托子 agent 超时没收后，宽限期到期兜底递交汇报，即使子 agent 流程永不退出，委托者必然收到汇报（原 R2 语义迁入 ReportExtractionModule）。
/// 验证：
///   - 宽限期生命周期（Timer + IsInGracePeriod）自持于 ReportExtractionModule。
///   - 宽限期到期记录超时 Failure（不设 HasReport，R6）+ 经句柄 SetReport 兜底递交 + Cancel LinkedCts（R7）。
/// </summary>
public class DelegationTimeoutReportTests : IDisposable
{
    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    private static readonly FieldInfo GracePeriodField =
        typeof(ReportExtractionModule).GetField("GracePeriod", BindingFlags.Public | BindingFlags.Static)
        ?? throw new InvalidOperationException("ReportExtractionModule.GracePeriod 字段不存在");

    /// <summary>反射注入短宽限期（测试后恢复），使宽限期硬 Timer 可在测试内触发（生产值为 5 分钟）。</summary>
    private static void SetGracePeriod(TimeSpan value) => GracePeriodField.SetValue(null, value);

    [Fact]
    public async Task 宽限期到期_汇报兜底递交到委托者()
    {
        BuiltInDefinitions.RegisterAll();
        var originalGracePeriod = (TimeSpan)GracePeriodField.GetValue(null)!;
        try
        {
            SetGracePeriod(TimeSpan.FromMilliseconds(300));

            // 委托者（父 agent）
            var parent = TestAgentFactory.Create();
            var request = new DelegationRequest { DelegationJson = "{}" };
            var service = new SubAgentDelegationService(
                parent, "del-timeout", "CodeImplementation",
                boundRoleId: "CodeImplementationRole",
                delegationConfigs: null,
                request);
            var handle = new AgentHandle("del-timeout", service);
            service.SetHandle(handle);

            // 子 agent——模拟"流程永不退出"：仅挂 DelegationModule + MainHandle，不启动流程
            var child = TestAgentFactory.Create();
            handle.SetTargetAgent(child);
            child.MainHandle = handle;
            using var linkedCts = new CancellationTokenSource();
            var delModule = new DelegationModule("del-timeout", "CodeImplementation", "实现 X", linkedCts, parent.Id);
            delModule.Register(child);
            child.ContextManager!.RegisterContributor(delModule);

            // 阶段6：委托超时没收 + 宽限期（原 AgentFlowModule.OnDelegationTimeout 触发链路的后半段）
            var extraction = ReportExtractionModule.EnsureReportExtractionModule(child);
            extraction.Activate();        // 没收（工具黑名单 + 注入提示）
            extraction.StartGracePeriod(); // 启动宽限期（原宽限期 Timer 迁入）

            // 宽限期未到期：标志已置位
            Assert.True(extraction.IsInGracePeriod);

            // 关键断言：即使子 agent 流程永不退出（无 SubmitReport），宽限期到期后兜底 SetReport——委托者必然收到汇报
            var report = await handle.ReportTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal("Failure", report.ReportTypeId);
            Assert.Contains("委托超时", report.ReportJson);

            // R6：超时兜底不写 HasReport（保持"未提交汇报"状态，归档判定 RuntimeInterrupted 可恢复）——
            // 改 RecordReportToParent 写父侧元数据 + SetReport 递交
            Assert.False(delModule.HasReport);

            // R7：Cancel LinkedCts 使流程退出。SetReport（TrySetResult，RunContinuationsAsynchronously）后
            // await 的 continuation 异步调度，可能早于同线程后续的 Cancel——SpinWait 等待取消信号生效。
            Assert.True(System.Threading.SpinWait.SpinUntil(() => linkedCts.IsCancellationRequested, TimeSpan.FromSeconds(2)));
        }
        finally
        {
            SetGracePeriod(originalGracePeriod);
        }
    }
}
