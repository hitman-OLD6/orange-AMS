using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 内置定义测试--8 委托类型 + 8 Role 注册与绑定关系 + WebTools 注册验证。
/// 更新：CodeResearch 改名为 CodeAnalysis，新增 CodeSearcherRole + CodeSearchDelegation；
/// 百度爬虫改造：移除 SearchAndFetch，新增 WebSummaryDelegation + WebSummarizerRole。
/// </summary>
public class BuiltInDefinitionsTests
{
    [Fact]
    public void DelegationTypes_Registered()
    {
        // 单例属性验证--注册表需要宿主程序注册，这里验证单例可访问
        Assert.Equal("GenericDelivery", GenericDeliveryDelegation.Definition.TypeId);
        Assert.Equal("GenericOperation", GenericOperationDelegation.Definition.TypeId);
        Assert.Equal("CodeAnalysis", CodeAnalysisDelegation.Definition.TypeId);
        Assert.Equal("CodeSearch", CodeSearchDelegation.Definition.TypeId);
        Assert.Equal("CodeImplementation", CodeImplementationDelegation.Definition.TypeId);
        Assert.Equal("DirectoryOperation", DirectoryOperationDelegation.Definition.TypeId);
        Assert.Equal("WebResearch", WebResearchDelegation.Definition.TypeId);
        Assert.Equal("WebSummary", WebSummaryDelegation.Definition.TypeId);
    }

    [Fact]
    public void Roles_Registered()
    {
        Assert.Equal("AdapterRole", AdapterRole.Definition.RoleId);
        Assert.Equal("GeneralBusinessRole", GeneralBusinessRole.Definition.RoleId);
        Assert.Equal("CodeAnalyzerRole", CodeAnalyzerRole.Definition.RoleId);
        Assert.Equal("CodeSearcherRole", CodeSearcherRole.Definition.RoleId);
        Assert.Equal("CodeImplementationRole", CodeImplementationRole.Definition.RoleId);
        Assert.Equal("DirectoryOperationRole", DirectoryOperationRole.Definition.RoleId);
        Assert.Equal("WebResearchRole", WebResearchRole.Definition.RoleId);
        Assert.Equal("WebSummarizerRole", WebSummarizerRole.Definition.RoleId);
    }

    [Fact]
    public void AdapterRole_CanDelegate()
    {
        var types = AdapterRole.Definition.AllowedDelegationTypes;
        Assert.Equal(15, types.Count);
        Assert.Contains("GenericDelivery", types);
        Assert.Contains("GenericOperation", types);
        Assert.Contains("CodeAnalysis", types);
        Assert.Contains("CodeSearch", types);
        Assert.Contains("CodeImplementation", types);
        Assert.Contains("ProjectPlanning", types);
        Assert.Contains("TestProjectPlanning", types);
        Assert.Contains("DirectoryOperation", types);
        Assert.Contains("WebResearch", types);
        Assert.Contains("CodeFacetManager", types);
        Assert.Contains("AssistedDelivery", types);
        Assert.Contains("GodotOperator", types);
        Assert.Contains("UITester", types);
        Assert.Contains("WebSummary", types);
        Assert.Contains("ToolCreator", types);
    }

    [Fact]
    public void GeneralBusinessRole_CanDelegate()
    {
        var types = GeneralBusinessRole.Definition.AllowedDelegationTypes;
        Assert.Equal(7, types.Count);
    }

    [Theory]
    [InlineData(typeof(DirectoryOperationRole))]
    [InlineData(typeof(CodeSearcherRole))]
    [InlineData(typeof(WebSummarizerRole))]
    public void NonDelegatingRoles_CannotDelegate(Type roleType)
    {
        var instance = roleType.GetProperty("Definition")!.GetValue(null) as RoleDefinition;
        Assert.NotNull(instance);
        Assert.Empty(instance!.AllowedDelegationTypes);
    }

    [Fact]
    public void CodeAnalyzerRole_CanDelegateCodeSearch()
    {
        var types = CodeAnalyzerRole.Definition.AllowedDelegationTypes;
        Assert.Single(types);
        Assert.Contains("CodeSearch", types);
    }

    [Fact]
    public void WebResearchRole_CanDelegateWebSummary()
    {
        // 百度爬虫改造：联网研究角色解除"不可再委托"，可发起网页总结委托
        var types = WebResearchRole.Definition.AllowedDelegationTypes;
        Assert.Single(types);
        Assert.Contains("WebSummary", types);
    }

    [Fact]
    public void WebSummarizerRole_HasMinimalToolSet()
    {
        // 网页总结角色：FetchWebPage(落地文件) + 阅读能力（file-window/file-read 双阅读包）+ SubmitReport + 基础工具，无搜索/下载/写文件
        var tools = WebSummarizerRole.Definition.AllowedToolNames;
        Assert.Contains("web_FetchWebPage", tools);
        // ADR 0042：窗口工具移入 AllowedPackages 双阅读包声明（file-window 窗口化 + file-read 直接阅读）
        Assert.Contains("file-window", WebSummarizerRole.Definition.AllowedPackages);
        Assert.Contains("file-read", WebSummarizerRole.Definition.AllowedPackages);
        Assert.Contains("delegation_SubmitReport", tools);
        Assert.Contains("workspace_GetCurrentTime", tools);
        Assert.DoesNotContain("web_WebSearch", tools);
        Assert.DoesNotContain("web_DownloadFile", tools);
        Assert.DoesNotContain("file-op_WriteFile", tools);
        Assert.DoesNotContain("shell_ExecuteShell", tools);
    }

    [Fact]
    public void RoleToolWhitelists()
    {
        // AdapterRole 有委托工具
        Assert.Contains("delegation_SubmitDelegation", AdapterRole.Definition.AllowedToolNames);
        Assert.Contains("delegation_ListDelegation", AdapterRole.Definition.AllowedToolNames);
        Assert.Contains("delegation_GetDelegationSchema", AdapterRole.Definition.AllowedToolNames);

        // 执行类角色可加载工具包（消费 toolCreator 回传的 packageId）
        Assert.Contains("package_LoadToolPackage", AdapterRole.Definition.AllowedToolNames);
        Assert.Contains("package_LoadToolPackage", LppExecutionRole.Definition.AllowedToolNames);
        Assert.Contains("package_LoadToolPackage", PlannerExecutionRole.Definition.AllowedToolNames);

        // CodeAnalyzerRole 有 SubmitReport + 委托工具
        Assert.Contains("delegation_SubmitReport", CodeAnalyzerRole.Definition.AllowedToolNames);
        Assert.Contains("delegation_SubmitDelegation", CodeAnalyzerRole.Definition.AllowedToolNames);
        Assert.Contains("delegation_ListDelegation", CodeAnalyzerRole.Definition.AllowedToolNames);
        Assert.Contains("delegation_GetDelegationSchema", CodeAnalyzerRole.Definition.AllowedToolNames);

        // CodeSearcherRole 有 SubmitReport，无委托工具
        Assert.Contains("delegation_SubmitReport", CodeSearcherRole.Definition.AllowedToolNames);
        Assert.DoesNotContain("delegation_SubmitDelegation", CodeSearcherRole.Definition.AllowedToolNames);

        Assert.Contains("delegation_SubmitReport", CodeImplementationRole.Definition.AllowedToolNames);
        Assert.Contains("shell_ExecuteShell", CodeImplementationRole.Definition.AllowedToolNames);

        Assert.Contains("delegation_SubmitReport", DirectoryOperationRole.Definition.AllowedToolNames);
        Assert.Contains("file-op_CreateDirectory", DirectoryOperationRole.Definition.AllowedToolNames);

        Assert.Contains("delegation_SubmitReport", WebResearchRole.Definition.AllowedToolNames);

        // 无 Role 包含 DeleteFile（当前阶段不允许删除文件）
        Assert.DoesNotContain("file-op_DeleteFile", AdapterRole.Definition.AllowedToolNames);
        Assert.DoesNotContain("file-op_DeleteFile", CodeImplementationRole.Definition.AllowedToolNames);
        Assert.DoesNotContain("file-op_DeleteFile", DirectoryOperationRole.Definition.AllowedToolNames);
    }

    [Fact]
    public void DelegationBackendBinding()
    {
        // BoundRoleId 已迁移到 BackendConfig
        Assert.Equal("GeneralBusinessRole", ((SubAgentBackendConfig)BackendConfigResolver.Resolve(GenericDeliveryDelegation.Definition.BackendDefinitionId, GenericDeliveryDelegation.Definition.BackendConfigJson)!).BoundRoleId);
        Assert.Equal("GeneralBusinessRole", ((SubAgentBackendConfig)BackendConfigResolver.Resolve(GenericOperationDelegation.Definition.BackendDefinitionId, GenericOperationDelegation.Definition.BackendConfigJson)!).BoundRoleId);
        Assert.Equal("CodeAnalyzerRole", ((SubAgentBackendConfig)BackendConfigResolver.Resolve(CodeAnalysisDelegation.Definition.BackendDefinitionId, CodeAnalysisDelegation.Definition.BackendConfigJson)!).BoundRoleId);
        Assert.Equal("CodeSearcherRole", ((SubAgentBackendConfig)BackendConfigResolver.Resolve(CodeSearchDelegation.Definition.BackendDefinitionId, CodeSearchDelegation.Definition.BackendConfigJson)!).BoundRoleId);
        Assert.Equal("CodeImplementationRole", ((SubAgentBackendConfig)BackendConfigResolver.Resolve(CodeImplementationDelegation.Definition.BackendDefinitionId, CodeImplementationDelegation.Definition.BackendConfigJson)!).BoundRoleId);
        Assert.Equal("DirectoryOperationRole", ((SubAgentBackendConfig)BackendConfigResolver.Resolve(DirectoryOperationDelegation.Definition.BackendDefinitionId, DirectoryOperationDelegation.Definition.BackendConfigJson)!).BoundRoleId);
        Assert.Equal("WebResearchRole", ((SubAgentBackendConfig)BackendConfigResolver.Resolve(WebResearchDelegation.Definition.BackendDefinitionId, WebResearchDelegation.Definition.BackendConfigJson)!).BoundRoleId);
        Assert.Equal("WebSummarizerRole", ((SubAgentBackendConfig)BackendConfigResolver.Resolve(WebSummaryDelegation.Definition.BackendDefinitionId, WebSummaryDelegation.Definition.BackendConfigJson)!).BoundRoleId);
    }

    [Fact]
    public void DelegationCategories()
    {
        Assert.Equal(DelegationCategory.Delivery, GenericDeliveryDelegation.Definition.DelegationCategory);
        Assert.Equal(DelegationCategory.Operation, GenericOperationDelegation.Definition.DelegationCategory);
        Assert.Equal(DelegationCategory.Delivery, CodeAnalysisDelegation.Definition.DelegationCategory);
        Assert.Equal(DelegationCategory.Delivery, CodeSearchDelegation.Definition.DelegationCategory);
        Assert.Equal(DelegationCategory.Operation, CodeImplementationDelegation.Definition.DelegationCategory);
        Assert.Equal(DelegationCategory.Operation, DirectoryOperationDelegation.Definition.DelegationCategory);
        Assert.Equal(DelegationCategory.Delivery, WebResearchDelegation.Definition.DelegationCategory);
        Assert.Equal(DelegationCategory.Delivery, WebSummaryDelegation.Definition.DelegationCategory);
    }

    [Fact]
    public void DelegationSchemas_NotEmpty()
    {
        Assert.NotNull(GenericDeliveryDelegation.Definition.FormType);
        Assert.NotNull(CodeAnalysisDelegation.Definition.FormType);
        Assert.NotNull(CodeSearchDelegation.Definition.FormType);
        Assert.NotNull(WebSummaryDelegation.Definition.FormType);
    }

    [Fact]
    public void WorkflowPrompts()
    {
        // 通用委托无 WorkflowPrompt
        Assert.Null(GenericDeliveryDelegation.Definition.WorkflowPrompt);
        Assert.Null(GenericOperationDelegation.Definition.WorkflowPrompt);

        // 专业委托有 WorkflowPrompt
        Assert.NotNull(CodeAnalysisDelegation.Definition.WorkflowPrompt);
        Assert.NotNull(CodeSearchDelegation.Definition.WorkflowPrompt);
        Assert.NotNull(CodeImplementationDelegation.Definition.WorkflowPrompt);
        Assert.NotNull(DirectoryOperationDelegation.Definition.WorkflowPrompt);
        Assert.NotNull(WebResearchDelegation.Definition.WorkflowPrompt);
        Assert.NotNull(WebSummaryDelegation.Definition.WorkflowPrompt);
    }

    [Fact]
    public void Role_Keyword_Declaration()
    {
        // 代码搜索者：最低成本；代码分析者：高质量；适配器：最强
        Assert.Equal(RoutingKeyword.Cheapest, CodeSearcherRole.Definition.Keyword);
        Assert.Equal(RoutingKeyword.HighQuality, CodeAnalyzerRole.Definition.Keyword);
        Assert.Equal(RoutingKeyword.Max, AdapterRole.Definition.Keyword);
    }

    [Fact]
    public void Registry_RegisterAndGet()
    {
        // 清理其他测试可能残留的注册表状态，确保测试隔离。
        // 注意：清空的是全局静态注册表，必须 finally 恢复内置定义，否则污染后续测试
        //（依赖内置定义的测试若未自注册会偶发失败——P6 任务 6.6 flaky 根因）。
        DelegationTypeRegistry.Clear();
        RoleDefinitionRegistry.Clear();
        try
        {
            // 测试注册表功能
            DelegationTypeRegistry.Register(CodeAnalysisDelegation.Definition);
            var definition = DelegationTypeRegistry.Get("CodeAnalysis");
            Assert.NotNull(definition);
            Assert.Equal("CodeAnalysis", definition!.TypeId);

            var visible = DelegationTypeRegistry.GetVisible(new HashSet<string> { "CodeAnalysis", "WebResearch" });
            Assert.Single(visible); // 只有 CodeAnalysis 注册了

            RoleDefinitionRegistry.Register(CodeAnalyzerRole.Definition);
            var role = RoleDefinitionRegistry.Get("CodeAnalyzerRole");
            Assert.NotNull(role);
        }
        finally
        {
            // 恢复内置定义，避免清空全局注册表污染后续测试
            BuiltInDefinitions.RegisterAll();
        }
    }

    // ═══════════════════════════════════════
    //  WebTools 注册与工具验证
    // ═══════════════════════════════════════

    [Fact]
    public void WebTools_HasThreeTools()
    {
        // WebTools 应有 3 个 [ToolFunction] 方法：WebSearch / FetchWebPage / DownloadFile（SearchAndFetch 已移除）
        var type = typeof(Orange.Ams.Tools.BuiltIn.WebTools);
        var methods = type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(m => m.GetCustomAttributes(typeof(Orange.Ams.Tools.ToolFunctionAttribute), false).Any())
            .ToList();

        Assert.Equal(3, methods.Count);

        var names = methods.Select(m => m.Name).ToList();
        Assert.Contains("WebSearch", names);
        Assert.Contains("FetchWebPage", names);
        Assert.Contains("DownloadFile", names);
        Assert.DoesNotContain("SearchAndFetch", names);
    }

    [Fact]
    public void WebSearch_HasNoTavilyRawContentParameter()
    {
        // 百度爬虫方案：WebSearch 不再有 include_raw_content (bool) 参数（百度不提供全文）
        var method = typeof(Orange.Ams.Tools.BuiltIn.WebTools).GetMethod("WebSearch");
        Assert.NotNull(method);
        var parameters = method!.GetParameters();
        var hasIncludeRawContent = parameters.Any(p => p.Name == "includeRawContent" && p.ParameterType == typeof(bool));
        Assert.False(hasIncludeRawContent, "WebSearch 不应再有 include_raw_content 参数");
    }

    [Fact]
    public void DownloadFile_HasRequiredParameters()
    {
        var method = typeof(Orange.Ams.Tools.BuiltIn.WebTools).GetMethod("DownloadFile");
        Assert.NotNull(method);
        var parameters = method!.GetParameters();
        Assert.Contains(parameters, p => p.Name == "url" && p.ParameterType == typeof(string));
        Assert.Contains(parameters, p => p.Name == "targetPath" && p.ParameterType == typeof(string));
    }

    [Fact]
    public void WebResearchRole_HasExpandedToolSet()
    {
        var tools = WebResearchRole.Definition.AllowedToolNames;
        Assert.Equal(12, tools.Count);

        // 联网搜索（SearchAndFetch 已移除）
        Assert.Contains("web_WebSearch", tools);
        Assert.Contains("web_FetchWebPage", tools);
        Assert.DoesNotContain("SearchAndFetch", tools);
        // 文件下载
        Assert.Contains("web_DownloadFile", tools);
        // 文件读写（ADR 0042：窗口工具移入 AllowedPackages 双阅读包声明）
        Assert.Contains("file-window", WebResearchRole.Definition.AllowedPackages);
        Assert.Contains("file-read", WebResearchRole.Definition.AllowedPackages);
        Assert.Contains("file-op_WriteFile", tools);
        Assert.Contains("file-op_ReplaceInFile", tools);
        Assert.Contains("file-op_ListDirectory", tools);
        Assert.Contains("file-op_CreateDirectory", tools);
        Assert.Contains("file-find_SearchFiles", tools);
        Assert.Contains("file-find_SearchContent", tools);
        Assert.Contains("workspace_GetWorkspaceInfo", tools);
        // 汇报 + 基础
        Assert.Contains("delegation_SubmitReport", tools);
        Assert.Contains("workspace_GetCurrentTime", tools);

        // 不应有 ExecuteShell
        Assert.DoesNotContain("shell_ExecuteShell", tools);
    }

    [Fact]
    public void WebResearchWorkflowPrompt_IsDetailed()
    {
        var prompt = WebResearchDelegation.Definition.WorkflowPrompt;
        Assert.NotNull(prompt);
        // 应包含结构化工作流的7个步骤
        Assert.Contains("第1步", prompt);
        Assert.Contains("第7步", prompt);
        Assert.Contains("WebSearch", prompt); // 应引导使用百度搜索工具
        Assert.DoesNotContain("SearchAndFetch", prompt); // SearchAndFetch 已移除
        Assert.Contains("WebResearchResult", prompt); // 应引导使用专属汇报类型
        Assert.Contains("DownloadFile", prompt); // 应引导使用下载工具
        Assert.Contains("outputs/", prompt); // 应引导产物分流
    }

    [Fact]
    public void WebTools_RegisteredViaScanner()
    {
        // 验证 WebTools 可以被 ToolReflectionScanner 扫描注册
        var registry = new ToolRegistryModule();
        var scanner = new Orange.Ams.Tools.ToolReflectionScanner(registry.Register);
        scanner.ScanType(typeof(Orange.Ams.Tools.BuiltIn.WebTools));

        var tools = registry.GetAll();
        Assert.Equal(3, tools.Count);

        var toolNames = tools.Select(t => t.Name).ToList();
        Assert.Contains("web_WebSearch", toolNames);
        Assert.Contains("web_FetchWebPage", toolNames);
        Assert.Contains("web_DownloadFile", toolNames);
        Assert.DoesNotContain("SearchAndFetch", toolNames);
    }
}
