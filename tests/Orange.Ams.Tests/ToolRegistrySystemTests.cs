using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// ToolRegistrySystem 单元测试——验证可见性聚合 + 包装副本（if_wait/layer 注入）。
/// </summary>
public class ToolRegistrySystemTests
{
    private static ToolFunction CreateTestTool(string name, string package = "test")
    {
        return new ToolFunctionFromDelegate(
            package,
            name,
            "测试工具",
            new List<ToolParameter>(),
            typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, "\"ok\"")));
    }

    [Fact]
    public void RoleModule基线贡献_白名单内工具可见白名单外不可见()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateTestTool("GetCurrentTime", "workspace")); // 在 GeneralBusinessRole 白名单
        registry.Register(CreateTestTool("a"));              // 不在白名单
        registry.Register(CreateTestTool("b"));              // 不在白名单

        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var system = agent.ToolRegistry!.RegistrySystem!;
        var visible = system.GetVisibleTools();

        // 白名单叠加模型：基线默认全不可见，仅 RoleModule 贡献的白名单内工具可见
        Assert.Single(visible);
        Assert.Equal("workspace_GetCurrentTime", visible[0].Name);
    }

    [Fact]
    public void 单个贡献者_只返回白名单工具()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateTestTool("a"));
        registry.Register(CreateTestTool("b"));
        registry.Register(CreateTestTool("c"));
        registry.RegisterVisibilityContributor(new MockToolVisibilityContributor("test_a", "test_b"));

        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var system = agent.ToolRegistry!.RegistrySystem!;
        var visible = system.GetVisibleTools();

        Assert.Equal(2, visible.Count);
        Assert.Contains(visible, t => t.Name == "test_a");
        Assert.Contains(visible, t => t.Name == "test_b");
    }

    [Fact]
    public void 多个贡献者_并集模式()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateTestTool("a"));
        registry.Register(CreateTestTool("b"));
        registry.Register(CreateTestTool("c"));
        registry.RegisterVisibilityContributor(new MockToolVisibilityContributor("test_a"));
        registry.RegisterVisibilityContributor(new MockToolVisibilityContributor("test_b"));

        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var system = agent.ToolRegistry!.RegistrySystem!;
        var visible = system.GetVisibleTools();

        Assert.Equal(2, visible.Count);
        Assert.Contains(visible, t => t.Name == "test_a");
        Assert.Contains(visible, t => t.Name == "test_b");
    }

    [Fact]
    public void 贡献者返回不存在的工具名_忽略()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateTestTool("a"));
        registry.RegisterVisibilityContributor(new MockToolVisibilityContributor("test_a", "x"));

        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var system = agent.ToolRegistry!.RegistrySystem!;
        var visible = system.GetVisibleTools();

        Assert.Single(visible);
        Assert.Equal("test_a", visible[0].Name);
    }

    [Fact]
    public void GetVisibleTools_不注入layer参数()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateTestTool("GetCurrentTime", "workspace")); // 在 GeneralBusinessRole 白名单

        var agent = TestAgentFactory.CreateWithToolRegistry(registry);
        var system = agent.ToolRegistry!.RegistrySystem!;
        var visible = system.GetVisibleTools();

        Assert.Single(visible);
        // 简化模型：不再注入 layer 协议参数
        Assert.DoesNotContain(visible[0].Parameters, p => p.Name == "layer");
        Assert.DoesNotContain(visible[0].Parameters, p => p.Name == "if_wait");
    }

    [Fact]
    public void GetVisibleTools_原始工具不含layer()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateTestTool("a"));

        // 原始注册表中的工具不含 layer
        var allTools = registry.GetAll();
        Assert.Single(allTools);
        Assert.DoesNotContain(allTools[0].Parameters, p => p.Name == "layer");
    }
}
