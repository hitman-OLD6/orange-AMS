using Orange.Ams.Definitions;
using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 树快照 role 显示名刷新回归测试（2026-08-19 排查结论）：
/// 根因——grill 对齐者调用 SwitchToImplementation/AskQuestion 强制切换切 Role 后，FlowMonitorSystem 的
/// 持久树结构（_activeRoots）未重建，GetTreeSnapshot 的 DisplayName 仍为旧 RoleId（GrillAlignerRole）。
/// 修复——切 Role 后调用 AgentRegistry.RequestTreeRefresh() 触发 RebuildActiveTree。
/// 本文件守护「RequestTreeRefresh 后树快照反映 Role 变化」这一修复依赖的机制。
/// </summary>
public class FlowMonitorRoleRefreshTests
{
    [Fact]
    public void SwitchRole后RequestTreeRefresh_树快照DisplayName更新()
    {
        // 注册切换目标 RoleDefinition（RoleSwitchSystem.SwitchRole 要求定义已注册）
        RoleDefinitionRegistry.Register(ReflectorRole.Definition);

        var owner = TestAgentFactory.Create();
        var monitor = new FlowMonitorModule();
        monitor.Register(owner);
        foreach (var _ in monitor.CreateSystems(owner)) { }
        monitor.Initialize();

        try
        {
            // 初始：Role = GeneralBusinessRole → 树显示名含该 RoleId
            var before = monitor.GetTreeSnapshot().First();
            Assert.Contains(GeneralBusinessRole.Definition.RoleId, before.DisplayName);

            // 切 Role（grill 对齐者 SwitchToImplementation 语义等价）
            owner.Role!.SwitchRole(ReflectorRole.Definition.RoleId);

            // 未触发树刷新前，快照仍为旧 RoleId（复现原 bug：树快照陈旧）
            var stale = monitor.GetTreeSnapshot().First();
            Assert.Contains(GeneralBusinessRole.Definition.RoleId, stale.DisplayName);

            // 修复点：RequestTreeRefresh 触发 RebuildActiveTree → 树显示名更新为新 RoleId
            AgentRegistry.RequestTreeRefresh();
            var after = monitor.GetTreeSnapshot().First();
            Assert.Contains(ReflectorRole.Definition.RoleId, after.DisplayName);
        }
        finally
        {
            monitor.MonitorSystem?.Cleanup();
            AgentRegistry.Unregister(owner.Id);
        }
    }
}
