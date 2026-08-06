using System.Text.Json;
using System.Text.Json.Nodes;

using Orange.Ams.Definitions.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// POCO 定义序列化测试（part1-data-model 阶段 6）。
/// 验证：Role/Delegation/Report 定义 JSON 序列化往返；BackendConfigResolver 反序列化
/// （required+init 兼容、[JsonConstructor]、嵌套 PhaseManagement、枚举字符串、大小写不敏感读取）。
/// </summary>
public class PocoSerializationTests
{
    // ═══════════════ RoleDefinition 往返 ═══════════════

    [Fact]
    public void RoleDefinition_RoundTrip()
    {
        var role = AdapterRole.Definition;

        var json = JsonSerializer.Serialize(role, DefinitionsJsonOptions.Options);
        var back = JsonSerializer.Deserialize<RoleDefinition>(json, DefinitionsJsonOptions.Options)!;

        Assert.Equal(role.RoleId, back.RoleId);
        Assert.Equal(role.Name, back.Name);
        Assert.Equal(role.PromptText, back.PromptText);
        Assert.Equal(role.AllowedDelegationTypes, back.AllowedDelegationTypes);
        Assert.Equal(role.AllowedToolNames, back.AllowedToolNames);
        Assert.Equal(role.AllowedTags, back.AllowedTags);
        Assert.Equal(role.RequiredModalities, back.RequiredModalities);
        Assert.Equal(role.ScoringWeights?.Quality, back.ScoringWeights?.Quality);
        Assert.Equal(role.ScoringWeights?.Price, back.ScoringWeights?.Price);
        Assert.Equal(role.ScoringWeights?.CacheHitRate, back.ScoringWeights?.CacheHitRate);
        Assert.Equal(role.IsEntryRole, back.IsEntryRole);
    }

    [Fact]
    public void RoleDefinition_ScoringLambda_PreservesWeights()
    {
        // 反序列化后 ResolveScoringLambda 应保持权重语义（质量权重 25 → 高分者优先）
        var role = AdapterRole.Definition;
        var json = JsonSerializer.Serialize(role, DefinitionsJsonOptions.Options);
        var back = JsonSerializer.Deserialize<RoleDefinition>(json, DefinitionsJsonOptions.Options)!;

        var scoreHighQuality = back.ResolveScoringLambda()(5, 10, 0);
        var scoreLowQuality = back.ResolveScoringLambda()(5, 1, 0);
        Assert.True(scoreHighQuality > scoreLowQuality);
    }

    // ═══════════════ DelegationDefinition 往返 ═══════════════

    [Fact]
    public void DelegationDefinition_RoundTrip()
    {
        var delegation = CodeAnalysisDelegation.Definition;

        var json = JsonSerializer.Serialize(delegation, DefinitionsJsonOptions.Options);
        var back = JsonSerializer.Deserialize<DelegationDefinition>(json, DefinitionsJsonOptions.Options)!;

        Assert.Equal(delegation.TypeId, back.TypeId);
        Assert.Equal(delegation.Name, back.Name);
        Assert.Equal(delegation.Description, back.Description);
        Assert.Equal(delegation.DelegationCategory, back.DelegationCategory);
        Assert.Equal(delegation.BackendDefinitionId, back.BackendDefinitionId);
        Assert.Equal(delegation.ReportDefinitionIds, back.ReportDefinitionIds);
        Assert.NotNull(back.BackendConfigJson);
    }

    [Fact]
    public void DelegationDefinition_EnumSerializedAsString()
    {
        var delegation = GenericOperationDelegation.Definition;
        var json = JsonSerializer.Serialize(delegation, DefinitionsJsonOptions.Options);

        // 枚举字符串（JsonStringEnumConverter 默认按枚举名序列化，反序列化验证）
        var back = JsonSerializer.Deserialize<DelegationDefinition>(json, DefinitionsJsonOptions.Options)!;
        Assert.Equal(DelegationCategory.Operation, back.DelegationCategory);
        // camelCase 属性名（WriteIndented 下冒号后有空格）
        Assert.Contains("\"typeId\"", json);
        Assert.Contains("\"backendDefinitionId\"", json);
    }

    [Fact]
    public void DelegationDefinition_CaseInsensitivePropertyRead()
    {
        // 版本资产 JSON 用 camelCase 属性名，读入需大小写不敏感
        var json = """{"typeId":"GenericDelivery","name":"通用交付委托","description":"x","delegationCategory":"Delivery"}""";
        var def = JsonSerializer.Deserialize<DelegationDefinition>(json, DefinitionsJsonOptions.Options)!;
        Assert.Equal("GenericDelivery", def.TypeId);
        Assert.Equal(DelegationCategory.Delivery, def.DelegationCategory);
    }

    // ═══════════════ ReportDefinition 往返 ═══════════════

    [Fact]
    public void ReportDefinition_RoundTrip()
    {
        var report = FailureReportDefinition.Definition;

        var json = JsonSerializer.Serialize(report, DefinitionsJsonOptions.Options);
        var back = JsonSerializer.Deserialize<ReportDefinition>(json, DefinitionsJsonOptions.Options)!;

        Assert.Equal(report.TypeId, back.TypeId);
        Assert.Equal(report.Name, back.Name);
        Assert.Equal(report.Description, back.Description);
    }

    // ═══════════════ BackendConfigResolver ═══════════════

    [Fact]
    public void BackendConfigResolver_SubAgentBackend()
    {
        var json = new JsonObject { ["boundRoleId"] = "GeneralBusinessRole" };
        var cfg = BackendConfigResolver.Resolve("SubAgentBackend", json) as SubAgentBackendConfig;

        Assert.NotNull(cfg);
        Assert.Equal("GeneralBusinessRole", cfg!.BoundRoleId);
    }

    [Fact]
    public void BackendConfigResolver_McpEnhancedBackend()
    {
        var json = new JsonObject
        {
            ["boundRoleId"] = "GodotOperatorRole",
            ["mcpServerIds"] = new JsonArray("godot-mcp-server"),
        };
        var cfg = BackendConfigResolver.Resolve("McpEnhancedBackend", json) as McpEnhancedBackendConfig;

        Assert.NotNull(cfg);
        Assert.Equal("GodotOperatorRole", cfg!.BoundRoleId);
        Assert.Equal(["godot-mcp-server"], cfg.McpServerIds);
    }

    [Fact]
    public void BackendConfigResolver_PhasedPlanningBackend_NestedPhaseManagement()
    {
        var json = new JsonObject
        {
            ["phaseManagement"] = new JsonObject
            {
                ["phaseRoleIds"] = new JsonArray("PlannerPlanningRole", "PlannerExecutionRole", "PlannerVerificationRole"),
                ["maxLoopCount"] = 5,
            },
        };
        var cfg = BackendConfigResolver.Resolve("PhasedPlanningBackend", json) as PhasedPlanningBackendConfig;

        Assert.NotNull(cfg);
        Assert.NotNull(cfg!.PhaseManagement);
        Assert.Equal(3, cfg.PhaseManagement.PhaseRoleIds.Length);
        Assert.Contains("PlannerPlanningRole", cfg.PhaseManagement.PhaseRoleIds);
        Assert.Equal(5, cfg.PhaseManagement.MaxLoopCount);
    }

    [Fact]
    public void BackendConfigResolver_InternalDelegationBackend_JsonConstructor()
    {
        var json = new JsonObject { ["targetRoleId"] = "DebugTargetRole" };
        var cfg = BackendConfigResolver.Resolve("InternalDelegationBackend", json) as InternalDelegationBackendConfig;

        Assert.NotNull(cfg);
        Assert.Equal("DebugTargetRole", cfg!.TargetRoleId);
    }

    [Fact]
    public void BackendConfigResolver_UnknownOrNull_ReturnsNull()
    {
        Assert.Null(BackendConfigResolver.Resolve("UnknownBackend", new JsonObject()));
        Assert.Null(BackendConfigResolver.Resolve("SubAgentBackend", null));
        Assert.Null(BackendConfigResolver.Resolve("", new JsonObject()));
    }

    [Fact]
    public void BackendConfigResolver_TimeoutSeconds_RoundTrip()
    {
        var json = new JsonObject { ["boundRoleId"] = "WebResearchRole", ["timeoutSeconds"] = 3600 };
        var cfg = BackendConfigResolver.Resolve("SubAgentBackend", json) as SubAgentBackendConfig;

        Assert.NotNull(cfg);
        Assert.Equal(3600, cfg!.TimeoutSeconds);
    }

    // ═══════════════ 内置定义注册完整性 ═══════════════

    [Fact]
    public void RegisterAll_RegistersCommonReports()
    {
        BuiltInDefinitions.RegisterAll();
        // 通用汇报常驻（CommonReportTypeIds）
        foreach (var id in ReportDefinitionRegistry.CommonReportTypeIds)
            Assert.NotNull(ReportDefinitionRegistry.Get(id));
    }

    [Fact]
    public void GetAll_ContainsEntryRoleAndKeyDelegations()
    {
        BuiltInDefinitions.RegisterAll();
        Assert.NotNull(RoleDefinitionRegistry.Get("AdapterRole"));
        Assert.NotNull(RoleDefinitionRegistry.Get("GeneralBusinessRole"));
        Assert.NotNull(DelegationTypeRegistry.Get("GenericDelivery"));
        Assert.NotNull(DelegationTypeRegistry.Get("ProjectPlanning"));
        Assert.NotNull(DelegationTypeRegistry.Get("TestProjectPlanning"));
    }
}
