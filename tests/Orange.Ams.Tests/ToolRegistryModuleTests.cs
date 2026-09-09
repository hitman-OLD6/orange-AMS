using Orange.Ams.Context;
using Orange.Ams.Context.Records;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// ToolRegistryModule 单元测试——验证注册表数据维护。
/// </summary>
public class ToolRegistryModuleTests
{
    private static ToolFunction CreateTestTool(string name)
    {
        return new ToolFunctionFromDelegate(
            "test",
            name,
            "测试工具",
            new List<ToolParameter>(),
            typeof(string),
            (ctx, ct) => Task.FromResult(ToolResult.Success(ctx.ToolCallId, "\"ok\"")));
    }

    private static ToolCallHandle CreateHandle(string toolCallId = "tc-1", string functionName = "func")
    {
        var entry = new ParseResultEntry("build-1");
        return new ToolCallHandle(toolCallId, functionName, "{}", entry, TimeSpan.FromSeconds(60));
    }

    [Fact]
    public void Register_工具注册成功()
    {
        var registry = new ToolRegistryModule();
        var tool = CreateTestTool("tool_a");

        registry.Register(tool);

        Assert.Same(tool, registry.Get("test_tool_a"));
    }

    [Fact]
    public void Register_重复注册抛异常()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateTestTool("dup"));

        Assert.Throws<InvalidOperationException>(() => registry.Register(CreateTestTool("dup")));
    }

    [Fact]
    public void Get_未注册工具返回null()
    {
        var registry = new ToolRegistryModule();

        Assert.Null(registry.Get("不存在"));
    }

    [Fact]
    public void GetAll_返回所有已注册工具()
    {
        var registry = new ToolRegistryModule();
        registry.Register(CreateTestTool("a"));
        registry.Register(CreateTestTool("b"));
        registry.Register(CreateTestTool("c"));

        Assert.Equal(3, registry.GetAll().Count);
    }

    [Fact]
    public void RegisterVisibilityContributor_注册成功()
    {
        var registry = new ToolRegistryModule();
        var contributor = new TestHelpers.MockToolVisibilityContributor("a", "b");

        registry.RegisterVisibilityContributor(contributor);

        Assert.Single(registry.GetVisibilityContributors());
    }

    [Fact]
    public void AllocateLayer_返回语义化layerId()
    {
        var registry = new ToolRegistryModule();

        string layer1 = registry.AllocateLayer();
        string layer2 = registry.AllocateLayer();

        Assert.StartsWith("auto_", layer1);
        Assert.StartsWith("auto_", layer2);
        Assert.NotEqual(layer1, layer2);
    }

    [Fact]
    public void RegisterToolCall_Handle注册到layer()
    {
        var registry = new ToolRegistryModule();
        string layerId = registry.AllocateLayer();

        var handle = CreateHandle();
        registry.RegisterToolCall(layerId, handle);

        var handles = registry.GetLayerHandles(layerId);
        Assert.Single(handles);
        Assert.Same(handle, handles[0]);
    }

    // ===== tool 句柄归档元数据（S3/IQ5）=====

    [Fact]
    public void RecordToolArchive_归档存取()
    {
        var registry = new ToolRegistryModule();

        registry.RecordToolArchive(new ToolArchiveMetadata
        {
            ToolCallId = "tc-1",
            FunctionName = "func",
            ArgumentsJson = """{"a":1}""",
            Timeout = TimeSpan.FromSeconds(30),
            Layer = "layer-1",
            OwnerEntryBuildId = "build-1",
        });

        var meta = registry.TryGetToolArchive("tc-1");
        Assert.NotNull(meta);
        Assert.Equal("func", meta!.FunctionName);
        Assert.Equal("layer-1", meta.Layer);
        Assert.Equal("build-1", meta.OwnerEntryBuildId);
        Assert.Single(registry.GetToolArchives());

        Assert.True(registry.TryGetToolArchive("tc-1") != null);
        Assert.Null(registry.TryGetToolArchive("no-such"));

        registry.ClearToolArchives();
        Assert.Empty(registry.GetToolArchives());
    }

    [Fact]
    public void ToolRegistryModule_存档读档_toolArchives无损()
    {
        var registry = new ToolRegistryModule();
        var agent = TestHelpers.TestAgentFactory.CreateWithToolRegistry(registry); // 注册到 Agent（Serialize 需要 InstanceId）

        registry.RecordToolArchive(new ToolArchiveMetadata
        {
            ToolCallId = "tc-1",
            FunctionName = "func",
            ArgumentsJson = """{"a":1}""",
            Timeout = TimeSpan.FromSeconds(30),
            Layer = "layer-1",
            OwnerEntryBuildId = "build-1",
        });

        var json = registry.Serialize();
        var restored = new ToolRegistryModule();
        restored.Deserialize(json);

        var meta = restored.TryGetToolArchive("tc-1");
        Assert.NotNull(meta);
        Assert.Equal("func", meta!.FunctionName);
        Assert.Equal("""{"a":1}""", meta.ArgumentsJson);
        Assert.Equal(TimeSpan.FromSeconds(30), meta.Timeout);
        Assert.Equal("layer-1", meta.Layer);
        Assert.Equal("build-1", meta.OwnerEntryBuildId);
    }

    [Fact]
    public void IsLayerComplete_layer不存在返回true()
    {
        var registry = new ToolRegistryModule();

        Assert.True(registry.IsLayerComplete("nonexistent"));
    }

    [Fact]
    public void IsLayerComplete_所有Handle完成返回true()
    {
        var registry = new ToolRegistryModule();
        string layerId = registry.AllocateLayer();

        var handle = CreateHandle();
        registry.RegisterToolCall(layerId, handle);

        // 未完成（CompletedCount=0 < TotalCount=1）
        Assert.False(registry.IsLayerComplete(layerId));

        // ADR 0026：递增 CompletedCount（Handle 完成时由 ToolExecutionSystem 调用）
        registry.IncrementCompleted(layerId);
        Assert.True(registry.IsLayerComplete(layerId));
    }
}
