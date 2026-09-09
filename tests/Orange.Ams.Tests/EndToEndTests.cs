using Orange.Ams;
using Orange.Ams.AiService;
using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 端到端验证测试——验证提示词注入和工具注册（不经过 LLM）。
/// </summary>
public class EndToEndTests
{
    /// <summary>
    /// 测试 1：提示词注入验证（不经过 LLM）。
    /// 构造 Agent（含 RoleModule + InstructionModule），调用 ContextBuildSystem.Execute()，
    /// 验证 messages 前两条为 system role，分别含系统提示词和指令提示词标识。
    /// </summary>
    [Fact]
    public void 提示词注入_Role与Instruction贡献系统与指令消息()
    {
        var agent = TestAgentFactory.Create();

        var buildSystem = agent.ContextManager!.BuildSystem!;
        var request = buildSystem.Execute();

        // grill-context-section-ordering：唯一 system = Instruction 基础指令（system section），
        // Role 提示词改 User 注入 role-prompt section。GeneralBusinessRole 有委托能力 →
        // 消息按 SectionOrder：system（基础指令）→ instruction（委托协议 user）→ role-prompt（user）
        Assert.True(request.Messages.Count >= 3);
        Assert.Equal("system", request.Messages[0].Author.Label);
        Assert.Equal("user", request.Messages[1].Author.Label);
        Assert.Equal("user", request.Messages[2].Author.Label);

        // 第一条 Content 含"回复格式"或"行为规则"（Instruction 基础指令 = 系统提示词）
        var systemContent = GetMessageContent(request.Messages[0]);
        Assert.True(
            systemContent.Contains("回复格式") || systemContent.Contains("行为规则"),
            "系统提示词应包含'回复格式'或'行为规则'");

        // 第三条 Content 含"通用助手"（Role 提示词标识，role-prompt section）
        var roleContent = GetMessageContent(request.Messages[2]);
        Assert.Contains("通用助手", roleContent);
    }

    /// <summary>
    /// 测试 2：GetCurrentTime 工具注册验证。
    /// 构造 Agent，调用 TestAgentFactory.RegisterGetCurrentTime，
    /// 验证 ToolRegistry.GetAll() 含 GetCurrentTime，
    /// 验证 GetVisibleTools() 含 GetCurrentTime（含 layer 协议参数，ADR 0024：if_wait 已废弃）。
    /// </summary>
    [Fact]
    public void 工具注册_GetCurrentTime注册并可见()
    {
        var agent = TestAgentFactory.Create();

        // 注册前：无工具
        Assert.Empty(agent.ToolRegistry!.GetAll());

        // 注册 GetCurrentTime
        TestAgentFactory.RegisterGetCurrentTime(agent.ToolRegistry!);

        // 验证 ToolRegistry.GetAll() 含 GetCurrentTime
        var allTools = agent.ToolRegistry!.GetAll();
        Assert.Single(allTools);
        Assert.Equal("workspace_GetCurrentTime", allTools[0].Name);

        // 验证 GetVisibleTools() 含 GetCurrentTime（简化模型：不注入 layer 协议参数）
        var visibleTools = agent.ToolRegistry!.RegistrySystem!.GetVisibleTools();
        Assert.Single(visibleTools);
        Assert.Equal("workspace_GetCurrentTime", visibleTools[0].Name);
        Assert.DoesNotContain(visibleTools[0].Parameters, p => p.Name == "if_wait");
        Assert.DoesNotContain(visibleTools[0].Parameters, p => p.Name == "layer");
        // 原始参数 timezone 仍在
        Assert.Contains(visibleTools[0].Parameters, p => p.Name == "timezone");
    }

    /// <summary>拼接消息所有片段内容为单个字符串。</summary>
    private static string GetMessageContent(Orange.Ams.Message message)
    {
        return string.Join("", message.Fragments.Select(f => f.Content));
    }
}
