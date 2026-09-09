using System.Text.Json;

using Orange.Ams.Tests.TestHelpers;
using Orange.Ams.Tools;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// 资产/工具结果 JSON 序列化编码守护测试（R4）：
/// 序列化输出可读汉字（而非 \uXXXX），反序列化兼容旧转义格式。
/// </summary>
[Collection("ams-tests")]
public class SerializationEncodingTests
{
    private readonly TestTempDirFixture _fixture;

    public SerializationEncodingTests(TestTempDirFixture fixture)
    {
        _fixture = fixture;
    }

    private sealed class SampleAsset
    {
        public string Id { get; set; } = "sample";
        public string Name { get; set; } = "代码搜索助手";
        public string PromptText { get; set; } = "你是代码搜索专家，负责快速搜索代码。";
    }

    [Fact]
    public void DefinitionsJsonOptions_序列化含中文对象_输出可读汉字()
    {
        var json = JsonSerializer.Serialize(new SampleAsset(), DefinitionsJsonOptions.Options);

        Assert.Contains("代码搜索助手", json);
        Assert.Contains("你是代码搜索专家", json);
        Assert.DoesNotContain("\\u", json);
    }

    [Fact]
    public void DefinitionsJsonOptions_反序列化旧转义格式_兼容()
    {
        // 旧资产文件为 \uXXXX 转义形式，改动后仍需正常解析
        const string oldJson = """{"id":"sample","name":"\u4EE3\u7801\u641C\u7D22\u52A9\u624B","promptText":"\u6D4B\u8BD5"}""";

        var asset = JsonSerializer.Deserialize<SampleAsset>(oldJson, DefinitionsJsonOptions.Options);

        Assert.NotNull(asset);
        Assert.Equal("代码搜索助手", asset!.Name);
        Assert.Equal("测试", asset.PromptText);
    }

    [Fact]
    public void ToolResult_错误消息含中文_ResultJson输出中文原文()
    {
        var result = ToolResult.Error("call-1", "文件窗口不存在");

        Assert.Equal(ToolResultStatus.Error, result.Status);
        Assert.Contains("文件窗口不存在", result.ResultJson);
        Assert.DoesNotContain("\\u", result.ResultJson);
    }

    [Fact]
    public void ToolResult_超时消息含中文_ResultJson输出中文原文()
    {
        var result = ToolResult.Timeout("call-1", "工具执行超时");

        Assert.Contains("工具执行超时", result.ResultJson);
        Assert.DoesNotContain("\\u", result.ResultJson);
    }

    [Fact]
    public void ToolPackageStore_写盘含中文packageJson_输出可读汉字()
    {
        var tempRoot = _fixture.CreateTempDir("ams-serialization");
        try
        {
            ToolPackageStore.Configure(tempRoot);
            var manifest = new ToolPackageManifest
            {
                PackageId = "test-pkg",
                Tags = new List<string> { "测试标签" },
            };
            manifest.Tools.Add(new ToolManifestEntry
            {
                ToolId = "test_tool",
                Description = "测试工具描述",
            });

            ToolPackageStore.Save("test-pkg", manifest);

            var json = File.ReadAllText(Path.Combine(tempRoot, ".ams", "packages", "test-pkg", "package.json"));
            Assert.Contains("测试工具描述", json);
            Assert.Contains("测试标签", json);
            Assert.DoesNotContain("\\u", json);
        }
        finally
        {
            // 临时目录由 TestTempDirFixture 集合结束统一清理
        }
    }
}
