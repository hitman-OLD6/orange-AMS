using Orange.Ams;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Modules;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 前缀区稳定性回归测试（grill-context-section-ordering R6）：
/// 1. workspace 环境信息移入中间区（不再破坏 instruction 前缀）
/// 2. goal 前移到前缀区（conversation-long 之前）
/// 3. GrillDelegationModule 验收约束注入 goal（不再注入 instruction）
/// 4. 对话历史双阈值分流（阈值1=4000/阈值2=500）
/// 5. 滚动保留屏蔽改为固定占位替换（不删除）
/// </summary>
public class ContextSectionOrderingRegressionTests
{
    [Fact]
    public void DefaultSectionOrder_Goal在前缀区_Workspace在中间区()
    {
        var order = BuildContext.DefaultSectionOrder;
        var arr = order.ToArray();

        var goalIdx = Array.IndexOf(arr, "goal");
        var conversationLongIdx = Array.IndexOf(arr, "conversation-long");
        var conversationIdx = Array.IndexOf(arr, "conversation");
        var workspaceIdx = Array.IndexOf(arr, "workspace");

        // goal 在前缀区：位于 conversation-long 之前
        Assert.True(goalIdx >= 0, "SectionOrder 应包含 goal");
        Assert.True(goalIdx < conversationLongIdx, "goal 应位于 conversation-long 之前（前缀区）");

        // workspace 在中间区：位于 conversation-long 之后、conversation 之前
        Assert.True(workspaceIdx > conversationLongIdx, "workspace 应位于 conversation-long 之后（中间区）");
        Assert.True(workspaceIdx < conversationIdx, "workspace 应位于 conversation 之前（中间区）");
    }

    [Fact]
    public void GrillDelegationModule_Implementation阶段_验收约束注入Goal()
    {
        var module = new GrillDelegationModule("SomeBoundRole") { Phase = GrillPhase.Implementation };
        var operations = new ContextOperationContainer();
        var result = module.Build(operations, new BuildContext());

        var injectOp = Assert.IsType<InjectOperation>(Assert.Single(result.Operations));
        Assert.Equal("goal", injectOp.Section);
    }

    [Fact]
    public void GrillDelegationModule_Alignment阶段_不注入()
    {
        var module = new GrillDelegationModule("SomeBoundRole") { Phase = GrillPhase.Alignment };
        var operations = new ContextOperationContainer();
        var result = module.Build(operations, new BuildContext());

        Assert.Empty(result.Operations);
    }

    [Fact]
    public void ConversationModule_对话未超阈值1_全部入长期()
    {
        var conversation = new ConversationModule();
        conversation.AddEntry(new UserInputEntry("build-u1",
            new UserRecord("u-1", new string('a', 1000), DateTime.MinValue)));

        var operations = new ContextOperationContainer();
        var result = conversation.Build(operations, new BuildContext());

        // L=1000 ≤ 阈值1=4000 → 无后置区，全部入 conversation-long（永久区）
        var injectOp = Assert.IsType<InjectOperation>(Assert.Single(result.Operations));
        Assert.Equal("conversation-long", injectOp.Section);
    }

    [Fact]
    public void ConversationModule_对话超阈值1_切分到双Section()
    {
        var conversation = new ConversationModule();
        conversation.AddEntry(new UserInputEntry("build-u1",
            new UserRecord("u-1", new string('a', 4000), DateTime.MinValue)));
        var assistantEntry = new ParseResultEntry("build-a1");
        assistantEntry.SetAssistantRecord(new AssistantRecord("a-1", new string('b', 500), DateTime.MinValue));
        conversation.AddEntry(assistantEntry);

        var operations = new ContextOperationContainer();
        var result = conversation.Build(operations, new BuildContext());

        // L=4500 > 阈值1=4000 → targetConversation = min(500, 500) = 500
        // 从末尾累计：assistant(500) ≥ 500 → splitIndex=1
        // [0,1) → conversation-long（user 4000 字），[1,end] → conversation（assistant 500 字）
        var injectOps = result.Operations.OfType<InjectOperation>().ToList();
        Assert.Equal(2, injectOps.Count);
        Assert.Equal("conversation-long", injectOps[0].Section);
        Assert.Equal("conversation", injectOps[1].Section);
    }

    [Fact]
    public void ConversationModule_对话超阈值1加2_后置区贪婪接近阈值2()
    {
        var conversation = new ConversationModule();
        conversation.AddEntry(new UserInputEntry("build-u1",
            new UserRecord("u-1", new string('a', 4000), DateTime.MinValue)));
        var assistantEntry = new ParseResultEntry("build-a1");
        assistantEntry.SetAssistantRecord(new AssistantRecord("a-1", new string('b', 300), DateTime.MinValue));
        conversation.AddEntry(assistantEntry);
        conversation.AddEntry(new UserInputEntry("build-u2",
            new UserRecord("u-2", new string('c', 300), DateTime.MinValue)));

        var operations = new ContextOperationContainer();
        var result = conversation.Build(operations, new BuildContext());

        // L=4600 > 阈值1+阈值2=4500 → targetConversation = min(500, 600) = 500
        // 从末尾累计：300 + 300 = 600 ≥ 500 → splitIndex=1
        // [0,1) → conversation-long（user 4000 字），[1,end] → conversation（assistant 300 + user 300 = 600 字，略超阈值2，条目不可切分）
        var injectOps = result.Operations.OfType<InjectOperation>().ToList();
        Assert.Equal(3, injectOps.Count);
        Assert.Equal("conversation-long", injectOps[0].Section);
        Assert.Equal("conversation", injectOps[1].Section);
        Assert.Equal("conversation", injectOps[2].Section);
    }

    [Fact]
    public void WorkspaceModule_注入WorkspaceSection()
    {
        var temp = new TestTempDirFixture();
        var tempDir = temp.CreateTempDir();
        var agent = TestAgentFactory.CreateWithWorkspaceRoot(tempDir);
        var module = new WorkspaceModule();
        module.Register(agent);

        var operations = new ContextOperationContainer();
        var result = module.Build(operations, new BuildContext());

        // 至少注入根目录信息，全部注入 workspace section（不再注入 instruction）
        Assert.NotEmpty(result.Operations);
        Assert.All(result.Operations.OfType<InjectOperation>(), op => Assert.Equal("workspace", op.Section));
    }

    [Fact]
    public void RecordPostProcess_滚动保留屏蔽_用固定占位替换而非删除()
    {
        // 注册 HistoryRetentionCount=1 的工具（模拟 UpdatePlan 滚动保留）
        var toolRegistry = new ToolRegistryModule();
        toolRegistry.Register(new ToolFunctionFromDelegate(
            "test", "retained_tool", "滚动保留测试工具",
            new List<ToolParameter>(), typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, "\"ok\"")),
            historyRetentionCount: 1));

        var agent = TestAgentFactory.CreateWithToolRegistry(toolRegistry);
        var module = new RecordPostProcessModule();
        module.Register(agent);

        // 两个 ParseResultEntry，各含 1 次 retained_tool 调用
        var entry1 = new ParseResultEntry("build-1");
        entry1.SetAssistantRecord(new AssistantRecord("a-1", "第一次", DateTime.MinValue));
        entry1.RegisterToolCall(new ToolCallRecord("c-1", "tc-1", "test_retained_tool", "{\"n\":1}", DateTime.MinValue));
        entry1.SetToolResult("tc-1", new ToolResultRecord("r-1", "tc-1", "\"r1\"", ToolResultStatus.Success, DateTime.MinValue));

        var entry2 = new ParseResultEntry("build-2");
        entry2.SetAssistantRecord(new AssistantRecord("a-2", "第二次", DateTime.MinValue));
        entry2.RegisterToolCall(new ToolCallRecord("c-2", "tc-2", "test_retained_tool", "{\"n\":2}", DateTime.MinValue));
        entry2.SetToolResult("tc-2", new ToolResultRecord("r-2", "tc-2", "\"r2\"", ToolResultStatus.Success, DateTime.MinValue));

        var operations = new ContextOperationContainer();
        operations.Add(new InjectOperation("conversation-long", entry1));
        operations.Add(new InjectOperation("conversation-long", entry2));

        var result = module.Build(operations, new BuildContext());

        // 收集替换后条目的 fragment content（排除原始 InjectOperation，其内容被 Replace/InsertAfter 覆盖）
        var contents = new List<string>();
        foreach (var op in result.Operations)
        {
            ContainerEntry? entry = op switch
            {
                ReplaceOperation r => r.NewEntry,
                InsertAfterOperation ia => ia.Entry,
                _ => null,
            };
            if (entry is null) continue;
            foreach (var m in entry.ToMessages())
                foreach (var f in m.Fragments)
                    contents.Add(f.Content);
        }

        // 最旧调用（tc-1）的 call + result 被占位替换（固定占位 content）
        Assert.Equal(2, contents.Count(c => c == "{\"__retained__\":true}"));
        // 最新调用（tc-2）保留真实内容
        Assert.Contains("{\"n\":2}", contents);
        Assert.Contains("\"r2\"", contents);
        // 最旧调用的真实内容不再注入
        Assert.DoesNotContain("{\"n\":1}", contents);
        Assert.DoesNotContain("\"r1\"", contents);
    }

    [Fact]
    public void DefaultSectionOrder_Reference和Document在前缀区()
    {
        var arr = BuildContext.DefaultSectionOrder.ToArray();
        var goalIdx = Array.IndexOf(arr, "goal");
        var referenceIdx = Array.IndexOf(arr, "reference");
        var documentIdx = Array.IndexOf(arr, "document");
        var conversationLongIdx = Array.IndexOf(arr, "conversation-long");

        Assert.True(referenceIdx > goalIdx, "reference 应在 goal 之后");
        Assert.True(documentIdx > referenceIdx, "document 应在 reference 之后");
        Assert.True(referenceIdx < conversationLongIdx, "reference 应在 conversation-long 之前（前缀区）");
        Assert.True(documentIdx < conversationLongIdx, "document 应在 conversation-long 之前（前缀区）");
    }

    [Fact]
    public void FileWindowModule_Stale窗口_注入Document()
    {
        var module = new FileWindowModule("wid1", "/x/file.cs", "/x", 1, 10, 100, "UTF-8");
        module.LoadWindow("内容");
        module.MarkStale("测试失效");

        var operations = new ContextOperationContainer();
        var result = module.Build(operations, new BuildContext());

        var inject = Assert.Single(result.Operations.OfType<InjectOperation>());
        Assert.Equal("document", inject.Section);
    }

    [Fact]
    public void FileWindowModule_Active_目标在ConversationLong_InsertAfter到ConversationLong()
    {
        var temp = new TestTempDirFixture();
        var tempDir = temp.CreateTempDir();
        var filePath = Path.Combine(tempDir, "code.cs");
        var lines = Enumerable.Range(1, 20).Select(i => $"public void M{i}() {{ }}").ToList();
        File.WriteAllLines(filePath, lines);

        var operations = new ContextOperationContainer();
        operations.Add(new InjectOperation("conversation-long", new ParseResultEntry("target-1")));

        var module = new FileWindowModule("wid1", filePath, tempDir, 1, lines.Count, lines.Count, "UTF-8");
        module.LoadWindow(string.Join("\n", lines));
        module.UpdateLatestToolEntryBuildId("target-1");

        var result = module.Build(operations, new BuildContext());

        Assert.False(module.IsStale, $"窗口不应标 Stale: {module.StaleReason}");
        var insertAfter = Assert.Single(result.Operations.OfType<InsertAfterOperation>());
        Assert.Equal("conversation-long", insertAfter.Section);
        Assert.Equal("target-1", insertAfter.TargetBuildId);
    }
}
