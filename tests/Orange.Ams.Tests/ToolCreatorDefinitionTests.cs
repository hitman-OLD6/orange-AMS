using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// ToolCreator 委托/角色定义测试（元工具生成 R5/R6 落地）。
/// 覆盖：委托定义（TypeId/描述触发语义/表单/后端绑定/汇报）、角色定义（提示词核心规范/
/// 文档引用/工具白名单最小集）、汇报定义。
/// </summary>
public class ToolCreatorDefinitionTests
{
    // ═══════════════ 委托定义 ═══════════════

    [Fact]
    public void Delegation_Identity()
    {
        var d = ToolCreatorDelegation.Definition;
        Assert.Equal("ToolCreator", d.TypeId);
        Assert.Equal("工具创建委托", d.Name);
        Assert.Equal(DelegationCategory.Operation, d.DelegationCategory);
        Assert.Equal(typeof(ToolCreatorForm), d.FormType);
    }

    [Fact]
    public void Delegation_Description_ContainsTriggerSemantics()
    {
        // 触发语义：批量处理大量数据 / 高度流程化任务 → 脚本语言(.csx)高性能处理 → 回传 packageId
        var desc = ToolCreatorDelegation.Definition.Description;
        Assert.Contains("批量处理大量数据", desc);
        Assert.Contains("高度流程化", desc);
        Assert.Contains(".csx", desc);
        Assert.Contains("高性能处理", desc);
        Assert.Contains("packageId", desc);
    }

    [Fact]
    public void Delegation_ReusesSubAgentBackend()
    {
        // Q11：复用子 agent 委托后端（非 GrillBackend），绑定 ToolCreatorRole
        var config = BackendConfigResolver.Resolve(
            ToolCreatorDelegation.Definition.BackendDefinitionId, ToolCreatorDelegation.Definition.BackendConfigJson);
        Assert.NotNull(config);
        var sub = Assert.IsType<SubAgentBackendConfig>(config);
        Assert.Equal("ToolCreatorRole", sub.BoundRoleId);
        Assert.Equal("SubAgentBackend", ToolCreatorDelegation.Definition.BackendDefinitionId);
    }

    [Fact]
    public void Delegation_HasDedicatedReport()
    {
        Assert.Contains("ToolCreatorResult", ToolCreatorDelegation.Definition.ReportDefinitionIds);
    }

    [Fact]
    public void Delegation_HasWorkflowPrompt()
    {
        var prompt = ToolCreatorDelegation.Definition.WorkflowPrompt;
        Assert.NotNull(prompt);
        Assert.Contains("package_CreateTool", prompt);
        Assert.Contains("package_LoadToolPackage", prompt);
        Assert.Contains("SubmitReport", prompt);
        Assert.Contains("ToolCreatorResult", prompt);
    }

    [Fact]
    public void Form_HasRequiredAndOptionalFields()
    {
        var props = typeof(ToolCreatorForm).GetProperties().Select(p => p.Name).ToHashSet();
        Assert.Contains("Task", props);
        Assert.Contains("DataScope", props);
        Assert.Contains("Requirements", props);
        Assert.Contains("AcceptanceCriteria", props);
        Assert.Contains("PackageId", props);
    }

    // ═══════════════ 汇报定义 ═══════════════

    [Fact]
    public void ReportDefinition_Identity()
    {
        var r = ToolCreatorResultReportDefinition.Definition;
        Assert.Equal("ToolCreatorResult", r.TypeId);
        Assert.Equal(typeof(ToolCreatorResultReportForm), r.FormType);
        // R8：回传 packageId
        var props = typeof(ToolCreatorResultReportForm).GetProperties().Select(p => p.Name).ToHashSet();
        Assert.Contains("PackageId", props);
        Assert.Contains("ToolId", props);
    }

    // ═══════════════ 角色定义 ═══════════════

    [Fact]
    public void Role_Identity()
    {
        var role = ToolCreatorRole.Definition;
        Assert.Equal("ToolCreatorRole", role.RoleId);
        Assert.Equal("工具创建者", role.Name);
    }

    [Fact]
    public void Role_PromptText_ContainsDesignGuidance()
    {
        var prompt = ToolCreatorRole.Definition.PromptText;
        // 设计思路直接注入（Q11=a：代码规范已移除，只留设计思路）
        Assert.Contains("工具化判断", prompt);
        Assert.Contains("设计原则", prompt);
        Assert.Contains("性能优先", prompt);
        // 触发场景（批量/流程化任务优先工具化）
        Assert.Contains("批量处理大量数据", prompt);
        Assert.Contains("工具化", prompt);
        // 工作流程
        Assert.Contains("SubmitReport", prompt);
        Assert.Contains("ToolCreatorResult", prompt);
    }

    [Fact]
    public void Role_PromptText_StageGuidance_DevGuideTool()
    {
        var prompt = ToolCreatorRole.Definition.PromptText;
        // 阶段划分（Q12=a）：需求分析/设计阶段不读文档，正式开发阶段才调用注入工具
        Assert.Contains("dev-guide_GetToolDevGuide", prompt);
        Assert.Contains("需求分析阶段", prompt);
        Assert.Contains("设计阶段", prompt);
        Assert.Contains("正式开发阶段", prompt);
        Assert.Contains("不调用文档注入工具", prompt);
    }

    [Fact]
    public void Role_PromptText_HasNoDocPathReferences()
    {
        var prompt = ToolCreatorRole.Definition.PromptText;
        // Q13=a：删除文档路径引用（发布后无 docs，注入工具为唯一来源）
        Assert.DoesNotContain("TOOL-DEVELOPMENT-GUIDE.md", prompt);
        Assert.DoesNotContain("docs/元工具设计", prompt);
    }

    [Fact]
    public void Role_CannotDelegate()
    {
        // 被委托者不可再次委托
        Assert.Empty(ToolCreatorRole.Definition.AllowedDelegationTypes);
    }

    [Fact]
    public void Role_HasMinimalToolSet()
    {
        var tools = ToolCreatorRole.Definition.AllowedToolNames;
        // 元工具能力（R7：只有 toolCreator role 可用）
        Assert.Contains("package_CreateTool", tools);
        Assert.Contains("package_LoadToolPackage", tools);
        // 专有文档注入工具（Q10=a）
        Assert.Contains("dev-guide_GetToolDevGuide", tools);
        // 汇报
        Assert.Contains("delegation_SubmitReport", tools);
        // 文件读写（查看 .csx 源文件 + R11 硬盘编辑 .csx；ADR 0042：窗口工具移入双阅读包声明）
        Assert.Contains("file-window", ToolCreatorRole.Definition.AllowedPackages);
        Assert.Contains("file-read", ToolCreatorRole.Definition.AllowedPackages);
        Assert.Contains("file-op_WriteFile", tools);
        Assert.Contains("file-op_ReplaceInFile", tools);
        Assert.Contains("file-op_ListDirectory", tools);
        // 基础
        Assert.Contains("workspace_GetWorkspaceInfo", tools);
        Assert.Contains("workspace_GetCurrentTime", tools);
        // 最小集约束：无搜索/Shell/委托工具
        Assert.DoesNotContain("file-find_SearchFiles", tools);
        Assert.DoesNotContain("file-find_SearchContent", tools);
        Assert.DoesNotContain("shell_ExecuteShell", tools);
        Assert.DoesNotContain("delegation_SubmitDelegation", tools);
        Assert.DoesNotContain("delegation_ListDelegation", tools);
        Assert.DoesNotContain("delegation_GetDelegationSchema", tools);
    }

    // ═══════════════ 文档注入工具 ═══════════════

    [Fact]
    public void DevGuideTool_Exists_WithDevGuidePackage()
    {
        // 工具应归 dev-guide 包，全名 dev-guide_GetToolDevGuide（可见性由 ToolCreatorRole 白名单授权；ADR 0041：ams 拆包）
        var type = typeof(Orange.Ams.Tools.BuiltIn.ToolDevGuideTools);
        Assert.NotNull(type);
        Assert.Contains("dev-guide", type.GetCustomAttributes(typeof(Orange.Ams.Tools.ToolPackageAttribute), false)
            .Cast<Orange.Ams.Tools.ToolPackageAttribute>()
            .Select(a => a.Package));
        var method = type.GetMethod("GetToolDevGuide");
        Assert.NotNull(method);
        Assert.True(method!.GetCustomAttributes(typeof(Orange.Ams.Tools.ToolFunctionAttribute), false).Any(),
            "GetToolDevGuide 应为 [ToolFunction] 工具");
    }

    [Fact]
    public void DevGuideText_ContainsCoreSpecs()
    {
        var text = Orange.Ams.Tools.BuiltIn.ToolDevGuideTools.DevGuideText;
        // result 构造（用户点名）
        Assert.Contains("ToolResult.Success", text);
        Assert.Contains("ToolResult.Error", text);
        Assert.Contains("JsonSerializer.Serialize", text);
        // 开发方式
        Assert.Contains("[ToolFunction", text);
        Assert.Contains("[ToolParameter", text);
        // 元工具协议
        Assert.Contains("package_CreateTool", text);
        Assert.Contains("package_LoadToolPackage", text);
        Assert.Contains("一个 .csx = 一个 tool", text);
        // 错误处理与开发清单
        Assert.Contains("三段式", text);
        Assert.Contains("开发清单", text);
        // 不包含设计思路（设计思路在 PromptText，文档只放规范与示例，Q11=a）
        Assert.DoesNotContain("阶段划分", text);
    }

    // ═══════════════ 能力缺口汇报表单（阶段四，Q16=a） ═══════════════

    [Fact]
    public void CapabilityGapReportForm_SupportsToolDevelopment()
    {
        var props = typeof(CapabilityGapReportForm).GetProperties().Select(p => p.Name).ToHashSet();
        // 保留核心字段
        Assert.Contains("Gap", props);
        Assert.Contains("Summary", props);
        Assert.Contains("AvailableCapabilities", props);
        // 支撑开发合适 tool 的新字段（Q16=a）
        Assert.Contains("TaskDescription", props);
        Assert.Contains("DataCharacteristics", props);
        Assert.Contains("ExpectedBehavior", props);
        Assert.Contains("AttemptedSolutions", props);
        Assert.Contains("ToolSuggestion", props);
        // 移除的字段
        Assert.DoesNotContain("RequiredCapability", props);
        Assert.DoesNotContain("SuggestedDelegation", props);
        // AttemptedSolutions 复用通用方案类型
        var attemptedProp = typeof(CapabilityGapReportForm).GetProperty("AttemptedSolutions");
        Assert.Equal(typeof(List<AttemptedSolution>), attemptedProp!.PropertyType);
    }
}
