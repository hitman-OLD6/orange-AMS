using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// LayerState 单元测试（ADR 0026）——验证 TotalCount/CompletedCount/IsLayerComplete/HasPendingBlockingLayer。
/// </summary>
public class LayerStateTests
{
    private static ToolCallHandle CreateHandle(string toolCallId = "tc-1")
    {
        var entry = new Orange.Ams.Context.ParseResultEntry("build-1");
        return new ToolCallHandle(toolCallId, "func", "{}", entry, TimeSpan.FromSeconds(60));
    }

    [Fact]
    public void AllocateLayer_初始TotalCount为零()
    {
        var registry = new ToolRegistryModule();
        string layerId = registry.AllocateLayer();

        var state = registry.GetLayerState(layerId);
        Assert.NotNull(state);
        Assert.Equal(0, state!.TotalCount);
        Assert.Equal(0, state.CompletedCount);
        Assert.False(state.IsAsync);
    }

    [Fact]
    public void RegisterToolCall_递增TotalCount()
    {
        var registry = new ToolRegistryModule();
        string layerId = registry.AllocateLayer();

        registry.RegisterToolCall(layerId, CreateHandle("tc-1"));
        registry.RegisterToolCall(layerId, CreateHandle("tc-2"));

        var state = registry.GetLayerState(layerId);
        Assert.Equal(2, state!.TotalCount);
        Assert.Equal(0, state.CompletedCount);
    }

    [Fact]
    public void IsLayerComplete_计数判定_未完成返回false()
    {
        var registry = new ToolRegistryModule();
        string layerId = registry.AllocateLayer();
        registry.RegisterToolCall(layerId, CreateHandle("tc-1"));

        Assert.False(registry.IsLayerComplete(layerId));
    }

    [Fact]
    public void IsLayerComplete_计数判定_全部完成返回true()
    {
        var registry = new ToolRegistryModule();
        string layerId = registry.AllocateLayer();
        registry.RegisterToolCall(layerId, CreateHandle("tc-1"));
        registry.RegisterToolCall(layerId, CreateHandle("tc-2"));

        registry.IncrementCompleted(layerId);
        Assert.False(registry.IsLayerComplete(layerId)); // 1/2

        registry.IncrementCompleted(layerId);
        Assert.True(registry.IsLayerComplete(layerId)); // 2/2
    }

    [Fact]
    public void HasPendingBlockingLayer_有未完成阻塞layer返回true()
    {
        var registry = new ToolRegistryModule();
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);

        string layerId = registry.AllocateLayer();
        registry.RegisterToolCall(layerId, CreateHandle("tc-1"));

        Assert.True(registry.HasPendingBlockingLayer());
    }

    [Fact]
    public void HasPendingBlockingLayer_全部完成返回false()
    {
        var registry = new ToolRegistryModule();
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);

        string layerId = registry.AllocateLayer();
        registry.RegisterToolCall(layerId, CreateHandle("tc-1"));
        registry.IncrementCompleted(layerId);

        Assert.False(registry.HasPendingBlockingLayer());
    }

    [Fact]
    public void HasPendingBlockingLayer_异步layer未完成返回false()
    {
        var registry = new ToolRegistryModule();
        var agent = TestAgentFactory.CreateWithToolRegistry(registry);

        string layerId = registry.AllocateLayer();
        registry.RegisterToolCall(layerId, CreateHandle("tc-1"));
        var state = registry.GetLayerState(layerId);
        state!.IsAsync = true; // 标记异步

        // 异步 layer 未完成不计入阻塞判定
        Assert.False(registry.HasPendingBlockingLayer());
    }
}
