using System.Reflection;

using Orange.Ams;
using Orange.Ams.AiService;
using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Systems;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;
using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 滚动保留（HistoryRetentionCount）测试——覆盖 HistoryRetentionPlanner 核心计算、
/// 字段链贯通（Attribute/FromMethod）与 RecordPostProcessModule 端到端屏蔽。
/// </summary>
public class HistoryRetentionPlannerTests
{
    /// <summary>构造带保留个数的工具。</summary>
    private static ToolFunction MakeTool(string toolId, int retention) =>
        new ToolFunctionFromDelegate(
            "test", toolId, "测试工具",
            Array.Empty<ToolParameter>(),
            typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, "\"ok\"")),
            historyRetentionCount: retention);

    /// <summary>构造含一次工具调用的 ParseResultEntry（无正文、无 result）。</summary>
    private static ParseResultEntry MakeEntry(string toolCallId, string functionName)
    {
        var entry = new ParseResultEntry("build-" + Guid.NewGuid().ToString("N"));
        entry.RegisterToolCall(new ToolCallRecord(
            "rec-" + toolCallId, toolCallId, functionName, "{}", DateTime.UtcNow));
        return entry;
    }

    [Fact]
    public void 未声明工具_返回空集合()
    {
        var entries = new[] { MakeEntry("c1", "undeclared"), MakeEntry("c2", "undeclared") };
        var masked = HistoryRetentionPlanner.ComputeMaskedToolCallIds(entries, _ => null);
        Assert.Empty(masked);
    }

    [Fact]
    public void 保留个数为零_返回空集合()
    {
        var tool = MakeTool("t", 0);
        var entries = new[]
        {
            MakeEntry("c1", "t"),
            MakeEntry("c2", "t"),
            MakeEntry("c3", "t"),
        };
        var masked = HistoryRetentionPlanner.ComputeMaskedToolCallIds(entries, name => name == "t" ? tool : null);
        Assert.Empty(masked);
    }

    [Fact]
    public void 未超限_返回空集合()
    {
        var tool = MakeTool("t", 5);
        var entries = new[]
        {
            MakeEntry("c1", "t"),
            MakeEntry("c2", "t"),
            MakeEntry("c3", "t"),
        };
        var masked = HistoryRetentionPlanner.ComputeMaskedToolCallIds(entries, name => name == "t" ? tool : null);
        Assert.Empty(masked);
    }

    [Fact]
    public void 超限_屏蔽最旧调用()
    {
        var tool = MakeTool("t", 1);
        var entries = new[]
        {
            MakeEntry("c1", "t"),
            MakeEntry("c2", "t"),
            MakeEntry("c3", "t"),
        };
        var masked = HistoryRetentionPlanner.ComputeMaskedToolCallIds(entries, name => name == "t" ? tool : null);
        Assert.Equal(2, masked.Count);
        Assert.Contains("c1", masked);
        Assert.Contains("c2", masked);
        Assert.DoesNotContain("c3", masked);
    }

    [Fact]
    public void 跨条目_按条目顺序累积()
    {
        var tool = MakeTool("t", 1);
        // 3 个条目，每个含 1 次调用，按顺序 c1 -> c2 -> c3
        var entries = new[]
        {
            MakeEntry("c1", "t"),
            MakeEntry("c2", "t"),
            MakeEntry("c3", "t"),
        };
        var masked = HistoryRetentionPlanner.ComputeMaskedToolCallIds(entries, name => name == "t" ? tool : null);
        Assert.Contains("c1", masked);
        Assert.Contains("c2", masked);
        Assert.DoesNotContain("c3", masked);
    }

    [Fact]
    public void 多工具_独立计数_其他工具保留()
    {
        var toolA = MakeTool("tool_a", 1);
        var toolB = MakeTool("tool_b", 0); // 不限制
        var entries = new[]
        {
            MakeEntry("a1", "tool_a"),
            MakeEntry("a2", "tool_a"),
            MakeEntry("b1", "tool_b"),
            MakeEntry("b2", "tool_b"),
        };
        var masked = HistoryRetentionPlanner.ComputeMaskedToolCallIds(
            entries, name => name == "tool_a" ? toolA : name == "tool_b" ? toolB : null);
        // 只有 tool_a 超限，屏蔽最旧的 a1；tool_b 全部保留
        Assert.Single(masked);
        Assert.Contains("a1", masked);
        Assert.DoesNotContain("a2", masked);
        Assert.DoesNotContain("b1", masked);
        Assert.DoesNotContain("b2", masked);
    }
}

public class HistoryRetentionFieldTests
{
    [Fact]
    public void ToolFunctionAttribute_默认保留个数为零()
    {
        var attr = new ToolFunctionAttribute("测试");
        Assert.Equal(0, attr.HistoryRetentionCount);
    }

    [Fact]
    public void UpdatePlan_特性声明保留个数为一()
    {
        var method = typeof(PhasedPlanningTools).GetMethod(nameof(PhasedPlanningTools.UpdatePlan))!;
        var attr = method.GetCustomAttribute<ToolFunctionAttribute>()!;
        Assert.Equal(1, attr.HistoryRetentionCount);
    }

    [Fact]
    public void UpdatePlan_反射解析保留个数为一()
    {
        var method = typeof(PhasedPlanningTools).GetMethod(nameof(PhasedPlanningTools.UpdatePlan))!;
        var func = new ToolFunctionFromMethod(method);
        Assert.Equal(1, func.HistoryRetentionCount);
    }
}

public class HistoryRetentionBuildTests
{
    /// <summary>构造带保留个数的工具。</summary>
    private static ToolFunction MakeTool(string toolId, int retention) =>
        new ToolFunctionFromDelegate(
            "test", toolId, "测试工具",
            Array.Empty<ToolParameter>(),
            typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, "\"ok\"")),
            historyRetentionCount: retention);

    /// <summary>构造含正文 + call + result 的 ParseResultEntry。</summary>
    private static ParseResultEntry MakeEntry(string toolCallId, string functionName, string body, string callArg, string resultJson)
    {
        var entry = new ParseResultEntry("build-" + Guid.NewGuid().ToString("N"));
        entry.SetAssistantRecord(new AssistantRecord("as-" + toolCallId, body, DateTime.UtcNow));
        entry.RegisterToolCall(new ToolCallRecord("rec-" + toolCallId, toolCallId, functionName, callArg, DateTime.UtcNow));
        entry.SetToolResult(toolCallId, new ToolResultRecord(
            "res-" + toolCallId, toolCallId, resultJson, ToolResultStatus.Success, DateTime.UtcNow));
        return entry;
    }

    /// <summary>构建上下文并返回 AiRequest（折叠后消息）。</summary>
    private static AiRequest BuildAll(Agent agent)
    {
        var buildSystem = new ContextBuildSystem(agent.ContextManager!, agent);
        return buildSystem.Execute();
    }

    /// <summary>拼接所有消息 Fragment 内容。</summary>
    private static string JoinFragments(AiRequest request)
        => string.Join("\n", request.Messages.Select(m => string.Join("", m.Fragments.Select(f => f.Content))));

    /// <summary>收集所有折叠后的 tool_calls 参数 JSON。</summary>
    private static IEnumerable<string> AllToolCallArguments(AiRequest request)
        => request.Messages.SelectMany(m => m.ToolCalls ?? Array.Empty<MessageToolCall>())
            .Select(tc => tc.ArgumentsJson);

    [Fact]
    public void 超限_最旧调用成对消失_正文保留()
    {
        var agent = TestAgentFactory.Create();
        agent.ToolRegistry!.Register(MakeTool("tool_retain", 1));
        agent.Conversation!.AddEntry(MakeEntry("c1", "test_tool_retain", "BODY_1", "{\"v\":\"CALL_1\"}", "{\"v\":\"RESULT_1\"}"));
        agent.Conversation.AddEntry(MakeEntry("c2", "test_tool_retain", "BODY_2", "{\"v\":\"CALL_2\"}", "{\"v\":\"RESULT_2\"}"));
        agent.Conversation.AddEntry(MakeEntry("c3", "test_tool_retain", "BODY_3", "{\"v\":\"CALL_3\"}", "{\"v\":\"RESULT_3\"}"));

        var request = BuildAll(agent);
        var output = JoinFragments(request);

        // 保留最近 1 次：最旧的 2 个调用（c1、c2）成对消失，仅 c3 保留
        Assert.DoesNotContain("RESULT_1", output);
        Assert.DoesNotContain("RESULT_2", output);
        Assert.Contains("RESULT_3", output);

        // 正文始终保留
        Assert.Contains("BODY_1", output);
        Assert.Contains("BODY_2", output);
        Assert.Contains("BODY_3", output);

        // 最旧调用的 call 参数消失（折叠进 ToolCalls）
        var allArgs = AllToolCallArguments(request).ToList();
        Assert.DoesNotContain(allArgs, a => a.Contains("CALL_1"));
        Assert.DoesNotContain(allArgs, a => a.Contains("CALL_2"));
        Assert.Contains(allArgs, a => a.Contains("CALL_3"));
    }

    [Fact]
    public void 未超限_全部保留()
    {
        var agent = TestAgentFactory.Create();
        agent.ToolRegistry!.Register(MakeTool("tool_retain", 1));
        agent.Conversation!.AddEntry(MakeEntry("c1", "test_tool_retain", "BODY_1", "{\"v\":\"CALL_1\"}", "{\"v\":\"RESULT_1\"}"));

        var request = BuildAll(agent);
        var output = JoinFragments(request);

        Assert.Contains("BODY_1", output);
        Assert.Contains("RESULT_1", output);
        var allArgs = AllToolCallArguments(request).ToList();
        Assert.Contains(allArgs, a => a.Contains("CALL_1"));
    }

    [Fact]
    public void 多工具_独立计数_其他工具保留()
    {
        var agent = TestAgentFactory.Create();
        agent.ToolRegistry!.Register(MakeTool("tool_a", 1));
        agent.ToolRegistry.Register(MakeTool("tool_b", 0)); // 不限制
        agent.Conversation!.AddEntry(MakeEntry("a1", "test_tool_a", "BODY_A1", "{\"v\":\"CALL_A1\"}", "{\"v\":\"RESULT_A1\"}"));
        agent.Conversation.AddEntry(MakeEntry("a2", "test_tool_a", "BODY_A2", "{\"v\":\"CALL_A2\"}", "{\"v\":\"RESULT_A2\"}"));
        agent.Conversation.AddEntry(MakeEntry("b1", "test_tool_b", "BODY_B1", "{\"v\":\"CALL_B1\"}", "{\"v\":\"RESULT_B1\"}"));

        var request = BuildAll(agent);
        var output = JoinFragments(request);

        // tool_a 最旧的 a1 被屏蔽，a2 保留
        Assert.DoesNotContain("RESULT_A1", output);
        Assert.Contains("RESULT_A2", output);
        // tool_b 不限制，全部保留
        Assert.Contains("RESULT_B1", output);
        // 正文全部保留
        Assert.Contains("BODY_A1", output);
        Assert.Contains("BODY_A2", output);
        Assert.Contains("BODY_B1", output);

        var allArgs = AllToolCallArguments(request).ToList();
        Assert.DoesNotContain(allArgs, a => a.Contains("CALL_A1"));
        Assert.Contains(allArgs, a => a.Contains("CALL_A2"));
        Assert.Contains(allArgs, a => a.Contains("CALL_B1"));
    }

    [Fact]
    public void 纯工具轮_全部超限_空条目移除()
    {
        var agent = TestAgentFactory.Create();
        agent.ToolRegistry!.Register(MakeTool("tool_retain", 1));
        // 两个纯工具轮条目（无正文），retention=1 -> 第 1 个条目被屏蔽且无正文，整体移除
        agent.Conversation!.AddEntry(MakeEntry("c1", "test_tool_retain", "", "{\"v\":\"CALL_1\"}", "{\"v\":\"RESULT_1\"}"));
        agent.Conversation.AddEntry(MakeEntry("c2", "test_tool_retain", "", "{\"v\":\"CALL_2\"}", "{\"v\":\"RESULT_2\"}"));

        var request = BuildAll(agent);
        var output = JoinFragments(request);

        Assert.DoesNotContain("RESULT_1", output);
        Assert.Contains("RESULT_2", output);

        var allArgs = AllToolCallArguments(request).ToList();
        Assert.DoesNotContain(allArgs, a => a.Contains("CALL_1"));
        Assert.Contains(allArgs, a => a.Contains("CALL_2"));
    }
}
