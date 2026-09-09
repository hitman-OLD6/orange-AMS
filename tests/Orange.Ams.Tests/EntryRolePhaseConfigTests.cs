using System.Text.Json;

using Orange.Ams.Definitions.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 入口 Role 阶段配置测试（part5-ui-adaptation 阶段 7）。
/// 覆盖：4 个内置入口 Role 的 PhaseConfig/IsEntryRole 声明、
/// PhaseManagementConfig 序列化往返（required+init 兼容）、
/// 生成的内置版本 roles JSON 含 phaseConfig/isEntryRole（P5-UI-1 验收断言）。
/// </summary>
public class EntryRolePhaseConfigTests
{
    // ═══════════════ 内置入口 Role 声明 ═══════════════

    [Fact]
    public void AdapterRole_IsEntryRole_NoPhaseConfig()
    {
        var role = AdapterRole.Definition;
        Assert.True(role.IsEntryRole);
        Assert.Null(role.PhaseConfig);
    }

    [Fact]
    public void PlannerPlanningRole_EntryRole_ThreePhaseConfig()
    {
        var role = PlannerPlanningRole.Definition;
        Assert.True(role.IsEntryRole);
        Assert.NotNull(role.PhaseConfig);
        Assert.Equal(
            ["PlannerPlanningRole", "PlannerExecutionRole", "PlannerVerificationRole"],
            role.PhaseConfig!.PhaseRoleIds);
        Assert.Null(role.PhaseConfig.MaxLoopCount);
        Assert.Equal(2, role.PhaseConfig.ExitPhaseIndex);
    }

    [Fact]
    public void TestPlannerAnalysisRole_EntryRole_ThreePhaseConfig()
    {
        var role = TestPlannerAnalysisRole.Definition;
        Assert.True(role.IsEntryRole);
        Assert.NotNull(role.PhaseConfig);
        Assert.Equal(
            ["TestPlannerAnalysisRole", "TestPlannerBuildingRole", "TestPlannerVerificationRole"],
            role.PhaseConfig!.PhaseRoleIds);
        Assert.Equal(5, role.PhaseConfig.MaxLoopCount);
        Assert.Equal(2, role.PhaseConfig.ExitPhaseIndex);
    }

    [Fact]
    public void LppDailyRole_EntryRole_SixPhaseConfig()
    {
        var role = LppDailyRole.Definition;
        Assert.True(role.IsEntryRole);
        Assert.NotNull(role.PhaseConfig);
        Assert.Equal(
            ["LppDailyRole", "LppInfoRole", "LppPlanningRole", "LppExecutionRole", "LppReviewRole", "LppAftermathRole"],
            role.PhaseConfig!.PhaseRoleIds);
        Assert.Equal(5, role.PhaseConfig.MaxLoopCount);
        Assert.Equal(0, role.PhaseConfig.ExitPhaseIndex);
        Assert.NotNull(role.PhaseConfig.IsolatedPhaseIndices);
        Assert.NotNull(role.PhaseConfig.HiddenPhaseIndices);
        Assert.Equal([0], role.PhaseConfig.IsolatedPhaseIndices!);
        Assert.Equal([0, 5], role.PhaseConfig.HiddenPhaseIndices!);
        Assert.Equal(0, role.PhaseConfig.DailyPhaseIndex);
        Assert.Equal(4, role.PhaseConfig.ReviewPhaseIndex);
    }

    // ═══════════════ PhaseManagementConfig 序列化往返 ═══════════════

    [Fact]
    public void PhaseManagementConfig_RoundTrip_RequiredAndInit()
    {
        var config = LppDailyRole.Definition.PhaseConfig!;
        var json = JsonSerializer.Serialize(config, DefinitionsJsonOptions.Options);
        var back = JsonSerializer.Deserialize<PhaseManagementConfig>(json, DefinitionsJsonOptions.Options)!;

        Assert.Equal(config.PhaseRoleIds, back.PhaseRoleIds);
        Assert.Equal(config.MaxLoopCount, back.MaxLoopCount);
        Assert.Equal(config.ExitPhaseIndex, back.ExitPhaseIndex);
        Assert.Equal(config.IsolatedPhaseIndices, back.IsolatedPhaseIndices);
        Assert.Equal(config.HiddenPhaseIndices, back.HiddenPhaseIndices);
        Assert.Equal(config.DailyPhaseIndex, back.DailyPhaseIndex);
        Assert.Equal(config.ReviewPhaseIndex, back.ReviewPhaseIndex);
    }

    [Fact]
    public void PhaseManagementConfig_NullArrays_RoundTrip()
    {
        var config = PlannerPlanningRole.Definition.PhaseConfig!;
        var json = JsonSerializer.Serialize(config, DefinitionsJsonOptions.Options);
        var back = JsonSerializer.Deserialize<PhaseManagementConfig>(json, DefinitionsJsonOptions.Options)!;

        Assert.Equal(config.PhaseRoleIds, back.PhaseRoleIds);
        Assert.Null(back.IsolatedPhaseIndices);
        Assert.Null(back.HiddenPhaseIndices);
        Assert.Null(back.DailyPhaseIndex);
        Assert.Null(back.ReviewPhaseIndex);
    }

    [Fact]
    public void RoleDefinition_PhaseConfig_RoundTrip()
    {
        var role = LppDailyRole.Definition;
        var json = JsonSerializer.Serialize(role, DefinitionsJsonOptions.Options);
        var back = JsonSerializer.Deserialize<RoleDefinition>(json, DefinitionsJsonOptions.Options)!;

        Assert.True(back.IsEntryRole);
        Assert.NotNull(back.PhaseConfig);
        Assert.Equal(role.PhaseConfig!.PhaseRoleIds, back.PhaseConfig!.PhaseRoleIds);
        Assert.Equal(role.PhaseConfig.MaxLoopCount, back.PhaseConfig.MaxLoopCount);
    }

    // ═══════════════ 内置版本 JSON 产物断言（P5-UI-1 验收） ═══════════════

    [Fact]
    public void BuiltinVersion_RolesJson_ContainsPhaseConfigAndIsEntryRole()
    {
        var assembly = typeof(Orange.Ams.Assets.BuiltinVersionProvider).Assembly;
        // 只收集 roles/ 目录下的资源（避免 CodeAnalysis 等 Role+Delegation 同名撞 key）
        var byId = new Dictionary<string, string>();
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!Orange.Ams.Assets.BuiltinVersionProvider.TryResolveBuiltinPath(name, out var rel))
                continue;
            if (!rel!.Replace('\\', '/').StartsWith("1.0/roles/", System.StringComparison.OrdinalIgnoreCase))
                continue;
            byId[System.IO.Path.GetFileNameWithoutExtension(rel!)] = name;
        }

        AssertRoleJson(byId, "AdapterRole", expectPhaseConfig: false);
        AssertRoleJson(byId, "PlannerPlanningRole", expectPhaseConfig: true);
        AssertRoleJson(byId, "TestPlannerAnalysisRole", expectPhaseConfig: true);
        AssertRoleJson(byId, "LppDailyRole", expectPhaseConfig: true);
    }

    private static void AssertRoleJson(Dictionary<string, string> byId, string roleId, bool expectPhaseConfig)
    {
        Assert.True(byId.TryGetValue(roleId, out var resourceName), $"{roleId} 应有内置版本定义 JSON");
        var assembly = typeof(Orange.Ams.Assets.BuiltinVersionProvider).Assembly;
        using var stream = assembly.GetManifestResourceStream(resourceName)!;
        var node = JsonSerializer.Deserialize<System.Text.Json.Nodes.JsonObject>(stream, DefinitionsJsonOptions.Options)!;

        Assert.True(node["isEntryRole"]?.GetValue<bool>() == true, $"{roleId} 应 isEntryRole=true");
        if (expectPhaseConfig)
            Assert.NotNull(node["phaseConfig"]?.AsObject()["phaseRoleIds"]);
        else
            Assert.Null(node["phaseConfig"]);
    }
}
