using Orange.Ams;
using Orange.Ams.App;
using Orange.Ams.Bridges;
using Orange.Ams.Handles;
using Orange.Ams.Serialization;
using Orange.Ams.AiService;
using Orange.Ams.Systems;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

Console.OutputEncoding = System.Text.Encoding.UTF8;

// ===== 解析参数 =====
var argsList = args.ToList();
var runSmoke = argsList.Contains("--smoke");
var runDelegationSmoke = argsList.Contains("--smoke-delegation");
var runWebResearchSmoke = argsList.Contains("--smoke-webresearch");
var enableGrill = argsList.Contains("--grill");

if (runSmoke)
{
    await RunSmokeTest();
    return;
}

if (runDelegationSmoke)
{
    await RunDelegationSmokeTest();
    return;
}

if (runWebResearchSmoke)
{
    await RunWebResearchSmokeTest();
    return;
}

// ===== 正常启动 =====
PrintBanner();

var app = new OrangeApp();
app.Initialize();
// 主通道新建/激活目标 AT 的默认桥接工厂（S2，2026-08-24）：Playground 用 Console 桥接
app.DefaultBridgeFactory = _ => new BridgeModule(new ConsoleOutputRenderer());

Console.WriteLine("框架初始化完成。");
Console.WriteLine($"Workspace Root: {app.Config.WorkspaceRoot}");
Console.WriteLine("委托后端: SubAgentBackend（新路径）");
var visibleTypes = DelegationTypeRegistry.GetVisible(RoleDefinitionRegistry.Get("AdapterRole")!.AllowedDelegationTypes);
Console.WriteLine($"可用委托类型: {visibleTypes.Count} ({string.Join(", ", visibleTypes.Select(x => x.TypeId))})");
Console.WriteLine();

Console.Write("新建 Adapter Agent 输入 1，新建 LPP Agent 输入 3，新建 UI 测试员 Agent 输入 4，读档输入 2（输入存档 ID）: ");
var choice = Console.ReadLine()?.Trim() ?? "1";

using var cts = new CancellationTokenSource();

if (choice == "1")
{
    app.CreateMainAgent(enableGrillMode: enableGrill, bridgeFactory: _ => new BridgeModule(new ConsoleOutputRenderer()));
    var effectiveGrill = enableGrill || app.Config.EnableGrillMode;
    Console.WriteLine($"主 Agent 已创建。Grill 模式: {(effectiveGrill ? "启用" : "未启用")}");
}
else if (choice == "3")
{
    // LPP 模式：PhaseConfig 注册已下沉 CreateMainAgent（P5-UI-2）
    app.CreateMainAgent(roleDefinitionId: "LppDailyRole", enableGrillMode: enableGrill, bridgeFactory: _ => new BridgeModule(new ConsoleOutputRenderer()));
    var effectiveGrill = enableGrill || app.Config.EnableGrillMode;
    Console.WriteLine($"LPP Agent 已创建。六阶段：Phase 0 日常维护 -> Phase 1-5 开发循环。Grill 模式: {(effectiveGrill ? "启用" : "未启用")}");
}
else if (choice == "4")
{
    // UI 测试员模式：根 Agent 直接用 UITesterRole，手动加载 screen-ops MCP
    var agent = app.CreateMainAgent(roleDefinitionId: "UITesterRole", enableGrillMode: false, bridgeFactory: _ => new BridgeModule(new ConsoleOutputRenderer()));

    // 手动加载 screen-ops MCP Server（正常流程由 McpEnhancedBackend 自动预装，根 Agent 需手动）
    try
    {
        await Orange.Ams.Mcp.McpLoader.LoadAsync(agent, "screen-ops", cts.Token);
        Console.WriteLine("screen-ops MCP Server 已加载。");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"screen-ops MCP Server 加载失败: {ex.Message}");
        Console.WriteLine("UI 测试员工具（ExecuteActions/TakeScreenshot）将无法正常工作。");
    }

    Console.WriteLine("UI 测试员 Agent 已创建。可用工具: ExecuteActions / TakeScreenshot / ExecuteShell。");
}
else
{
    Console.Write("输入存档 ID: ");
    var archiveId = Console.ReadLine()?.Trim();
    if (string.IsNullOrEmpty(archiveId))
    {
        Console.WriteLine("存档 ID 为空，退出。");
        return;
    }
    try
    {
        app.LoadMainAgent(archiveId, bridgeFactory: _ => new BridgeModule(new ConsoleOutputRenderer()));
        Console.WriteLine("主 Agent 已从存档恢复。");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"读档失败: {ex.Message}");
        return;
    }
}

Console.WriteLine("输入消息与 AI 对话，输入 /quit 退出。");
Console.WriteLine();

app.Bridge!.Start(cts.Token);

while (true)
{
    Console.Write("你> ");
    var input = Console.ReadLine();

    if (string.IsNullOrWhiteSpace(input))
        continue;

    if (input.Trim() == "/quit")
        break;

    try
    {
        await app.Bridge!.SubmitAndWaitAsync(input, cts.Token);
    }
    catch (OperationCanceledException)
    {
        break;
    }
}

cts.Cancel();
try { await app.Bridge!.WaitForCompletionAsync(cts.Token); } catch { }
app.Shutdown();

// ===== 辅助方法 =====

static void PrintBanner()
{
    Console.WriteLine("""
        ╔══════════════════════════════════════════╗
        ║       Orange AMS Playground              ║
        ║       Agent-Module-System 交互终端       ║
        ╚══════════════════════════════════════════╝
        """);
}

static async Task RunSmokeTest()
{
    Console.WriteLine("╔══════════════════════════════════════════╗");
    Console.WriteLine("║   Grill 模式冒烟测试 (代码级)           ║");
    Console.WriteLine("╚══════════════════════════════════════════╝");
    Console.WriteLine();

    int pass = 0, fail = 0;

    void Check(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            Console.WriteLine($"  ✅ {name}");
            pass++;
        }
        else
        {
            Console.WriteLine($"  ❌ {name}" + (detail != null ? $" — {detail}" : ""));
            fail++;
        }
    }

    // ═══ 1. 框架初始化 ═══
    Console.WriteLine("── 1. 框架初始化 ──");
    OrangeApp app;
    try
    {
        app = new OrangeApp();
        app.Initialize();
        Check("OrangeApp.Initialize()", true);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"  ❌ 初始化失败: {ex.Message}");
        return;
    }

    // ═══ 2. Role 注册 ═══
    Console.WriteLine("── 2. Grill Role 注册 ──");
    var grillAligner = RoleDefinitionRegistry.Get("GrillAlignerRole");
    Check("GrillAlignerRole 已注册", grillAligner is not null);

    var grillAnswerer = RoleDefinitionRegistry.Get("GrillAnswererRole");
    Check("GrillAnswererRole 已注册", grillAnswerer is not null);

    Check("GrillAlignerRole.RoleId", grillAligner?.RoleId == "GrillAlignerRole");
    Check("GrillAnswererRole.RoleId", grillAnswerer?.RoleId == "GrillAnswererRole");
    Check("GrillAlignerRole 含 CONTEXT 包装工具", grillAligner?.AllowedToolNames.Contains("WriteContext") == true);
    Check("GrillAlignerRole.AllowedDelegationTypes 为空", grillAligner?.AllowedDelegationTypes.Count == 0);
    Check("GrillAnswererRole 含 AnswerComplete",
        grillAnswerer?.AllowedToolNames.Contains("AnswerComplete") == true);
    Check("GrillAnswererRole 不含 SwitchToImplementation",
        grillAnswerer?.AllowedToolNames.Contains("SwitchToImplementation") == false);

    // ═══ 3. Grill 模式 Agent 创建 ═══
    Console.WriteLine("── 3. Grill 模式 Agent 创建 ──");
    Agent? mainAgent = null;
    string? docRootPath = null;
    try
    {
        mainAgent = app.CreateMainAgent(enableGrillMode: true, bridgeFactory: _ => new BridgeModule(new ConsoleOutputRenderer()));
        Check("CreateMainAgent(enableGrillMode:true) 不抛异常", true);

        var docMgr = mainAgent.GetModule<DocManagerModule>();
        docRootPath = docMgr?.DocRootPath;
        Check("DocManagerModule.DocRootPath 目录已创建（替代 TaskKBStore .db）",
            docRootPath is not null && Directory.Exists(docRootPath));
    }
    catch (Exception ex)
    {
        Check("CreateMainAgent(enableGrillMode:true)", false, ex.Message);
    }

    // ═══ 4. 模块注册验证 ═══
    Console.WriteLine("── 4. 模块注册 ──");
    if (mainAgent is not null)
    {
        var docMgr = mainAgent.GetModule<DocManagerModule>();
        Check("DocManagerModule 已注册到主 agent（替代 TaskKBRefModule + KBConnectorModule）", docMgr is not null);

        var taskConfig = mainAgent.GetModule<TaskConfigModule>();
        Check("TaskConfigModule 已注册到主 agent", taskConfig is not null);
        Check("TaskConfigModule.EnableGrillMode", taskConfig?.EnableGrillMode == true);
    }
    else
    {
        Check("DocManagerModule", false, "主 agent 创建失败，跳过模块检查");
        Check("TaskConfigModule.EnableGrillMode", false, "主 agent 创建失败，跳过模块检查");
    }

    // ═══ 5. DocManagerModule 文档系统验证 ═══
    Console.WriteLine("── 5. DocManagerModule 文档系统（替代 TaskKBStore CRUD）──");
    if (mainAgent is not null)
    {
        try
        {
            var docMgr = mainAgent.GetModule<DocManagerModule>()!;
            Check("DocRootPath 非空", !string.IsNullOrEmpty(docMgr.DocRootPath));
            Check("DocRootPath 目录存在", Directory.Exists(docMgr.DocRootPath));
            Check("DocsRoot 非空", !string.IsNullOrEmpty(docMgr.DocsRoot));

            // 文件系统文档 CRUD（替代 SQLite）
            var testDocPath = Path.Combine(docMgr.DocRootPath, "smoke-test.md");
            File.WriteAllText(testDocPath, "# 冒烟测试\n冒烟测试文档内容");
            var actualPath = docMgr.GetDocumentPath("any");
            Check("GetDocumentPath 返回路径", !string.IsNullOrEmpty(actualPath));
            Check("文档内容可读取", File.ReadAllText(actualPath!).Contains("冒烟测试文档内容"));
        }
        catch (Exception ex)
        {
            Check("DocManagerModule 文档系统", false, ex.Message);
        }
    }

    // ═══ 6. GrillDelegationModule 归档 ═══
    Console.WriteLine("── 6. GrillDelegationModule 归档 ──");
    try
    {
        var gdm = new GrillDelegationModule("TestBusinessRole")
        {
            Phase = GrillPhase.Alignment
        };
        gdm.Register(mainAgent!);  // Serialize 需要 Agent 注册

        var serialized = gdm.Serialize();
        Check("GrillDelegationModule.Serialize() 不抛异常", serialized is not null);

        var restored = new GrillDelegationModule();
        restored.Deserialize(serialized!);
        Check("GrillDelegationModule.Deserialize()", restored.BoundRoleId == "TestBusinessRole"
            && restored.Phase == GrillPhase.Alignment);
    }
    catch (Exception ex)
    {
        Check("GrillDelegationModule 归档", false, ex.Message);
    }

    // ═══ 7. 子 Agent 创建模拟 (grill 模式) ═══
    Console.WriteLine("── 7. 子 Agent 创建（模拟 grill 流程）──");
    if (mainAgent is not null)
    {
        try
        {
            // 模拟 DelegationHandlerSystem.StartDelegationAsync 的 grill 分支
            var grillAlignerDef = RoleDefinitionRegistry.Get("GrillAlignerRole")!;
            var bindingId = Guid.NewGuid().ToString("N");

            // 组装子 agent（模拟 AssembleChildOptions 用 GrillAlignerRole）
            var childOptions = new AgentOptions(
                new ConfigModule(),
                RoleModule.CreateFrom(grillAlignerDef),
                new InstructionModule(),
                new ContextManagerModule(),
                new ConversationModule(),
                new AiServiceModule(new Orange.Ams.AiService.AiServiceManager()),
                new ToolRegistryModule(),
                new DelegationHandlerModule(),
                new ArchiveModule(new InMemoryArchiveStore()),
                new AgentFlowModule());
            var childAgent = AgentBuilder.Create(childOptions);
            Check("子 Agent 创建成功", childAgent is not null);

            // 检查初始 Role
            Check("子 agent 初始 Role = GrillAlignerRole",
                childAgent!.Role is not null && childAgent.Role.RoleId == "GrillAlignerRole");

            // 注册 GrillDelegationModule
            var grillDelegation = new GrillDelegationModule("SomeBusinessRole");
            grillDelegation.Register(childAgent);
            Check("GrillDelegationModule 注册到子 agent",
                childAgent.GetModule<GrillDelegationModule>() is not null);
            Check("GrillDelegationModule.Phase = Alignment",
                childAgent.GetModule<GrillDelegationModule>()!.Phase == GrillPhase.Alignment);

            // 注册 DocManagerModule（替代 KBConnectorModule）
            var workspaceRoot = Orange.Ams.App.Environment.ResolveWorkspaceRoot(app.Config.WorkspaceRoot);
            var docMgr = DocManagerModule.CreateForMainAgent(workspaceRoot, childAgent.Id.ToString());
            docMgr.Register(childAgent);
            childAgent.ContextManager!.RegisterContributor(docMgr);
            Check("DocManagerModule 注册到子 agent（替代 KBConnectorModule）",
                childAgent.GetModule<DocManagerModule>() is not null);

            // 验证 Role 工具白名单
            var allowedTools = childAgent.Role!.AllowedToolNames;
            Check("子 agent 含 SwitchToImplementation", allowedTools.Contains("SwitchToImplementation"));
            Check("子 agent 含 WriteContext", allowedTools.Contains("WriteContext"));
            Check("子 agent 含 SearchContent", allowedTools.Contains("SearchContent"));
            Check("子 agent 不含 WriteRequirementDoc", !allowedTools.Contains("WriteRequirementDoc"),
                "WriteRequirementDoc 仅 GrillAnswererRole 持有");

            // Role 切换模拟
            childAgent.Role!.SwitchRole("AdapterRole");
            Check("SwitchRole → AdapterRole",
                childAgent.Role!.RoleId == "AdapterRole");

            // 销毁子 agent
            childAgent.Destroy();
            Check("子 Agent 销毁不抛异常", true);
        }
        catch (Exception ex)
        {
            Check("子 agent 创建流程", false, ex.Message);
        }
    }

    // ═══ 8. 清理 ═══
    Console.WriteLine("── 8. 清理 ──");
    try
    {
        app.Shutdown();
        Check("app.Shutdown() 不抛异常", true);
    }
    catch (Exception ex)
    {
        Check("app.Shutdown()", false, ex.Message);
    }

    // 清理 smoke 测试残留文件
    if (docRootPath is not null)
    {
        try
        {
            var smokeDoc = Path.Combine(docRootPath, "smoke-test.md");
            if (File.Exists(smokeDoc)) File.Delete(smokeDoc);
            Console.WriteLine("  ✅ smoke 测试文件已清理");
            pass++;
        }
        catch
        {
            Console.WriteLine("  ⚠️ smoke 测试文件清理延迟");
        }
    }

    // ═══ 结果汇总 ═══
    Console.WriteLine();
    Console.WriteLine("══════════════════════════════════════════");
    Console.WriteLine($"  冒烟测试结果: {pass} 通过, {fail} 失败 (共 {pass + fail} 项)");
    Console.WriteLine("══════════════════════════════════════════");

    if (fail > 0)
        System.Environment.Exit(1);
}

static async Task RunDelegationSmokeTest()
{
    Console.WriteLine("╔══════════════════════════════════════════╗");
    Console.WriteLine("║   通用委托兼容冒烟测试 (代码级)         ║");
    Console.WriteLine("╚══════════════════════════════════════════╝");
    Console.WriteLine();

    int pass = 0, fail = 0;

    void Check(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            Console.WriteLine($"  ✅ {name}");
            pass++;
        }
        else
        {
            Console.WriteLine($"  ❌ {name}" + (detail != null ? $" — {detail}" : ""));
            fail++;
        }
    }

    // ═══ 1. 委托类型注册 ═══
    Console.WriteLine("── 1. 委托类型注册 ──");
    OrangeApp? app = null;
    try
    {
        app = new OrangeApp();
        app.Initialize();
        Check("OrangeApp.Initialize()", true);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"  ❌ 初始化失败: {ex.Message}");
        return;
    }

    // 注册内置定义（OrangeApp.Initialize 可能已注册，RegisterAll 幂等安全）
    BuiltInDefinitions.RegisterAll();

    var deliveryDef = DelegationTypeRegistry.Get("GenericDelivery");
    Check("GenericDelivery 已注册", deliveryDef is not null);
    Check("GenericDelivery.BackendDefinitionId = SubAgentBackend",
        deliveryDef?.BackendDefinitionId == "SubAgentBackend");

    var operationDef = DelegationTypeRegistry.Get("GenericOperation");
    Check("GenericOperation 已注册", operationDef is not null);
    Check("GenericOperation.BackendDefinitionId = SubAgentBackend",
        operationDef?.BackendDefinitionId == "SubAgentBackend");

    // ═══ 2-5. 完整委托-汇报生命周期（快速抢占策略） ═══
    Console.WriteLine("── 2. 子 Agent 创建 + 委托汇报 ──");
    Agent? parent = null;
    AgentHandle? handle = null;
    try
    {
        // 构造带委托能力的父 Agent
        var manager = new AiServiceManager();
        var toolRegistry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(toolRegistry.Register);
        scanner.ScanType(typeof(DelegationTools));
        scanner.ScanType(typeof(PhasedPlanningTools));

        parent = AgentBuilder.Create(new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(RoleDefinitionRegistry.Get("AdapterRole")!),
            new InstructionModule(),
            new ContextManagerModule(),
            new ConversationModule(),
            new AiServiceModule(manager),
            toolRegistry,
            new DelegationHandlerModule(),
            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule()));
        parent.AgentTask = new AgentTask(parent);
        Check("父 Agent 创建成功", true);

        var def = DelegationTypeRegistry.Get("GenericDelivery")!;
        handle = parent.DelegationHandler!.SubmitDelegation(
            def, """{"goal":"smoke-test","deliverable":"verify"}""", "smoke-layer-1", null);
        Check("SubmitDelegation 返回有效 handle", true);

        // 快速轮询子 Agent（经句柄 TargetAgentId）
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Agent? child = null;
        while (child is null && sw.Elapsed < TimeSpan.FromSeconds(5))
        {
            if (handle!.TargetAgentId is Guid childId)
                child = AgentRegistry.Get(childId);
            await Task.Delay(10);
        }
        Check("子 Agent 已注册到 AgentRegistry", child is not null);

        if (child is not null)
        {
            Check("子 Agent Role = GeneralBusinessRole", child.Role!.RoleId == "GeneralBusinessRole");
            Check("子 Agent DelegationModule 已注入", child.GetModule<DelegationModule>() is not null);

            // SubmitReport 工具调用（写子 agent 自己的 DelegationModule）
            var context = new ToolCallContext(
                "smoke-report", new Dictionary<string, object?>(), child);
            var result = await DelegationTools.SubmitReport("Success", """{"result":"ok"}""", null, context);
            Check("SubmitReport 返回 Success", result.Status == ToolResultStatus.Success);
            Check("DelegationModule.HasReport = true", child.GetModule<DelegationModule>()!.HasReport);

            // handle 完成
            var report = await handle.ReportTask;
            Check("handle.ReportTask 完成 + ReportTypeId = Success",
                report.ReportTypeId == "Success");

            // 生命周期清理
            var sw2 = System.Diagnostics.Stopwatch.StartNew();
            while (!child.IsDestroyed && sw2.Elapsed < TimeSpan.FromSeconds(10))
                await Task.Delay(200);
            Check("子 Agent IsDestroyed = true", child.IsDestroyed);
            Check("AgentRegistry 已注销",
                AgentRegistry.Get(child.Id) is null);
        }
    }
    catch (Exception ex)
    {
        Check("委托生命周期", false, ex.Message);
    }

    try
    {
        app!.Shutdown();
        Check("app.Shutdown() 不抛异常", true);
    }
    catch (Exception ex)
    {
        Check("app.Shutdown()", false, ex.Message);
    }

    // ═══ 结果汇总 ═══
    Console.WriteLine();
    Console.WriteLine("══════════════════════════════════════════");
    Console.WriteLine($"  冒烟测试结果: {pass} 通过, {fail} 失败 (共 {pass + fail} 项)");
    Console.WriteLine("══════════════════════════════════════════");

    if (fail > 0)
        System.Environment.Exit(1);
}

static async Task RunWebResearchSmokeTest()
{
    Console.WriteLine("╔══════════════════════════════════════════╗");
    Console.WriteLine("║   联网搜索委托冒烟测试 (代码级)         ║");
    Console.WriteLine("╚══════════════════════════════════════════╝");
    Console.WriteLine();

    int pass = 0, fail = 0;

    void Check(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            Console.WriteLine($"  ✅ {name}");
            pass++;
        }
        else
        {
            Console.WriteLine($"  ❌ {name}" + (detail != null ? $" — {detail}" : ""));
            fail++;
        }
    }

    // ═══ 1. 框架初始化 ═══
    Console.WriteLine("── 1. 框架初始化与 WebTools 注册 ──");
    OrangeApp? app = null;
    try
    {
        app = new OrangeApp();
        app.Initialize();
        Check("OrangeApp.Initialize()", true);
    }
    catch (Exception ex)
    {
        Console.WriteLine($"  ❌ 初始化失败: {ex.Message}");
        return;
    }

    // ═══ 2. WebTools WebProxy 配置 ═══
    Console.WriteLine("── 2. WebProxy 配置 ──");
    try
    {
        var proxy = app.Config.WebProxy;
        Check("OrangeAppConfig.WebProxy 可读取", proxy is not null);
        Check("WebTools.WebProxy 与配置一致",
            WebTools.WebProxy == (string.IsNullOrEmpty(proxy) ? null : proxy));
    }
    catch (Exception ex)
    {
        Check("WebProxy 配置", false, ex.Message);
    }

    // ═══ 3. WebTools 工具注册验证 ═══
    Console.WriteLine("── 3. WebTools 工具扫描注册 ──");
    try
    {
        var tempRegistry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(tempRegistry.Register);
        scanner.ScanType(typeof(WebTools));

        var tools = tempRegistry.GetAll();
        Check("4 个工具已注册", tools.Count == 4,
            $"实际: {tools.Count} ({string.Join(", ", tools.Select(t => t.Name))})");

        var toolNames = tools.Select(t => t.Name).ToHashSet();
        Check("WebSearch 已注册", toolNames.Contains("WebSearch"));
        Check("FetchWebPage 已注册", toolNames.Contains("FetchWebPage"));
        Check("SearchAndFetch 已注册", toolNames.Contains("SearchAndFetch"));
        Check("DownloadFile 已注册", toolNames.Contains("DownloadFile"));

        var webSearch = tools.FirstOrDefault(t => t.Name == "WebSearch");
        Check("WebSearch 工具存在", webSearch is not null);
        if (webSearch is not null)
        {
            var hasIncludeParam = webSearch.Parameters.Any(p => p.Name == "includeRawContent");
            Check("WebSearch 包含 include_raw_content 参数", hasIncludeParam);
        }
    }
    catch (Exception ex)
    {
        Check("工具注册", false, ex.Message);
    }

    // ═══ 4. Role 定义绑定验证 ═══
    Console.WriteLine("── 4. Role 与委托绑定 ──");
    try
    {
        BuiltInDefinitions.RegisterAll();

        Check("WebResearchRole 已注册", RoleDefinitionRegistry.Get("WebResearchRole") is not null);
        Check("WebResearch 委托类型已注册", DelegationTypeRegistry.Get("WebResearch") is not null);

        var roleTools = RoleDefinitionRegistry.Get("WebResearchRole")!.AllowedToolNames;
        Check("WebResearchRole 包含 SubmitReport", roleTools.Contains("SubmitReport"));
        Check("WebResearchRole 包含 WebSearch", roleTools.Contains("WebSearch"));
        Check("WebResearchRole 包含 FetchWebPage", roleTools.Contains("FetchWebPage"));
        Check("WebResearchRole 包含 SearchAndFetch", roleTools.Contains("SearchAndFetch"));
        Check("WebResearchRole 包含 DownloadFile", roleTools.Contains("DownloadFile"));
        Check("WebResearchRole 包含 WriteFile", roleTools.Contains("WriteFile"));
        Check("WebResearchRole 包含 OpenFileWindow", roleTools.Contains("OpenFileWindow"));
        Check("WebResearchRole 包含 GetCurrentTime", roleTools.Contains("GetCurrentTime"));
        Check("WebResearchRole 工具总数 = 16", roleTools.Count == 16,
            $"实际: {roleTools.Count}");

        Check("WebResearchRole 不可再委托", RoleDefinitionRegistry.Get("WebResearchRole")!.AllowedDelegationTypes.Count == 0);

        var definition = DelegationTypeRegistry.Get("WebResearch")!;
        Check("WebResearch 委托类别 = Delivery", definition.DelegationCategory == DelegationCategory.Delivery);
        Check("WebResearch 绑定 WebResearchRole",
            ((SubAgentBackendConfig)BackendConfigResolver.Resolve(definition.BackendDefinitionId, definition.BackendConfigJson)!).BoundRoleId == "WebResearchRole");
        Check("WebResearch 汇报类型 = WebResearchResult",
            definition.ReportDefinitionIds.Contains("WebResearchResult"));
    }
    catch (Exception ex)
    {
        Check("Role 绑定", false, ex.Message);
    }

    // ═══ 5. WorkflowPrompt 验证 ═══
    Console.WriteLine("── 5. WorkflowPrompt ──");
    try
    {
        var prompt = DelegationTypeRegistry.Get("WebResearch")!.WorkflowPrompt;
        Check("WorkflowPrompt 非空", prompt is not null);
        if (prompt is not null)
        {
            Check("包含第1步（主题分析）", prompt.Contains("第1步"));
            Check("包含第6步（验证与汇报）", prompt.Contains("第6步"));
            Check("引导使用 SearchAndFetch", prompt.Contains("SearchAndFetch"));
            Check("引导使用 WebResearchResult 汇报", prompt.Contains("WebResearchResult"));
            Check("包含三种搜索深度", prompt.Contains("Overview") && prompt.Contains("Detailed") && prompt.Contains("Exhaustive"));
        }
    }
    catch (Exception ex)
    {
        Check("WorkflowPrompt", false, ex.Message);
    }

    // ═══ 6. 委托表单与汇报表单 ─═
    Console.WriteLine("── 6. 委托/汇报表单 ──");
    try
    {
        var def = DelegationTypeRegistry.Get("WebResearch")!;
        Check("FormType = WebResearchForm", def.FormType == typeof(WebResearchForm));

        var reportDef = ReportDefinitionRegistry.Get("WebResearchResult");
        Check("WebResearchResult 汇报定义已注册", reportDef is not null);
        if (reportDef is not null)
            Check("FormType = WebResearchResultForm", reportDef.FormType == typeof(WebResearchResultForm));
    }
    catch (Exception ex)
    {
        Check("表单验证", false, ex.Message);
    }

    // ═══ 7. 子 Agent 创建模拟 ═══
    Console.WriteLine("── 7. WebResearch 子 Agent 创建（模拟委托流程）──");
    try
    {
        Check("AdapterRole 可委托 WebResearch",
            RoleDefinitionRegistry.Get("AdapterRole")!.AllowedDelegationTypes.Contains("WebResearch"));

        var manager = new AiServiceManager();
        var toolRegistry = new ToolRegistryModule();
        var scanner = new ToolReflectionScanner(toolRegistry.Register);
        scanner.ScanType(typeof(DelegationTools));
        scanner.ScanType(typeof(PhasedPlanningTools));
        scanner.ScanType(typeof(WebTools));

        var         parent = AgentBuilder.Create(new AgentOptions(
            new ConfigModule(),
            RoleModule.CreateFrom(RoleDefinitionRegistry.Get("AdapterRole")!),
            new InstructionModule(),
            new ContextManagerModule(),
            new ConversationModule(),
            new AiServiceModule(manager),
            toolRegistry,
            new DelegationHandlerModule(),
            new ArchiveModule(new InMemoryArchiveStore()),
            new AgentFlowModule()));
        parent.AgentTask = new AgentTask(parent);
        Check("父 Agent 创建成功", parent is not null);

        var def = DelegationTypeRegistry.Get("WebResearch")!;
        var delegationJson = """{"researchTopic":"test topic","questions":["what is it?"],"depth":"Overview"}""";
        var handle = parent!.DelegationHandler!.SubmitDelegation(
            def, delegationJson, "webresearch-smoke", null)!;
        Check("SubmitDelegation 返回有效句柄", handle is not null);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        Agent? child = null;
        while (child is null && sw.Elapsed < TimeSpan.FromSeconds(5))
        {
            if (handle!.TargetAgentId is Guid childId)
                child = AgentRegistry.Get(childId);
            await Task.Delay(10);
        }
        Check("子 Agent 已注册到 AgentRegistry", child is not null);

        if (child is not null)
        {
            Check("子 Agent Role = WebResearchRole", child.Role!.RoleId == "WebResearchRole");

            var childTools = child!.ToolRegistry!.GetAll().Select(t => t.Name).ToHashSet();
            Check("子 Agent 含 WebSearch", childTools.Contains("WebSearch"));
            Check("子 Agent 含 FetchWebPage", childTools.Contains("FetchWebPage"));
            Check("子 Agent 含 SearchAndFetch", childTools.Contains("SearchAndFetch"));
            Check("子 Agent 含 DownloadFile", childTools.Contains("DownloadFile"));
            Check("子 Agent 含 WriteFile", childTools.Contains("WriteFile"));
            Check("子 Agent 含 SubmitReport", childTools.Contains("SubmitReport"));

            var context = new ToolCallContext("smoke-report", new Dictionary<string, object?>(), child);
            var reportJson = """{"summary":"done","sources":"[{\"title\":\"E\",\"url\":\"https://e.com\",\"credibility\":\"high\",\"findings\":\"T\"}]","analysis":"ok","uncertainties":"none"}""";
            var result = await DelegationTools.SubmitReport("WebResearchResult", reportJson, null, context);
            Check("SubmitReport(WebResearchResult) 返回 Success", result.Status == ToolResultStatus.Success);
            Check("DelegationModule HasReport = true", child.GetModule<DelegationModule>()!.HasReport);

            var sw2 = System.Diagnostics.Stopwatch.StartNew();
            while (!child.IsDestroyed && sw2.Elapsed < TimeSpan.FromSeconds(10))
                await Task.Delay(200);
            Check("子 Agent 已销毁", child.IsDestroyed);
        }
    }
    catch (Exception ex)
    {
        Check("委托流程模拟", false, ex.Message);
    }

    // ═══ 8. 清理 ═══
    Console.WriteLine("── 8. 清理 ──");
    try
    {
        app!.Shutdown();
        Check("app.Shutdown() 不抛异常", true);
    }
    catch (Exception ex)
    {
        Check("app.Shutdown()", false, ex.Message);
    }

    // ═══ 结果汇总 ═══
    Console.WriteLine();
    Console.WriteLine("══════════════════════════════════════════");
    Console.WriteLine($"  联网搜索委托冒烟测试: {pass} 通过, {fail} 失败 (共 {pass + fail} 项)");
    Console.WriteLine("══════════════════════════════════════════");

    if (fail > 0)
        System.Environment.Exit(1);
}
