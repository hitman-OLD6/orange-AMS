using Orange.Ams.AiService;

using Xunit;

namespace Orange.Ams.Tests;

using System.Text.Json.Nodes;

/// <summary>
/// AiServiceManager 单元测试——验证注册/查询/状态管理（public API）。
/// </summary>
public class AiServiceManagerTests
{
    /// <summary>测试用 client——不发送真实请求，仅用于注册测试。</summary>
    private class TestClient : IAiServiceClient
    {
        public string ProviderName => "test-provider";

        public void Initialize(System.Text.Json.JsonElement config, string apiKey) { }

        public Task<AiResponse> SendAsync(AiRequest request, CancellationToken ct)
            => Task.FromResult(new AiResponse("test", null, null, null));
    }

    [Fact]
    public void Register_服务注册成功()
    {
        var manager = new AiServiceManager();
        var client = new TestClient();

        manager.Register("svc-1", client, 0.8, 0.2);

        Assert.Equal(1, manager.ServiceCount);
    }

    [Fact]
    public void GetServiceInfo_返回已注册服务信息()
    {
        var manager = new AiServiceManager();
        var client = new TestClient();
        manager.Register("svc-1", client, 0.8, 0.2);

        var info = manager.GetServiceInfo("svc-1");

        Assert.NotNull(info);
        Assert.Equal("svc-1", info!.ServiceId);
        Assert.Equal("test-provider", info.Provider);
        Assert.Equal(0.8, info.Quality);
        Assert.Equal(0.2, info.Cost);
    }

    [Fact]
    public void GetServiceInfo_未注册服务返回null()
    {
        var manager = new AiServiceManager();

        var info = manager.GetServiceInfo("不存在");

        Assert.Null(info);
    }

    [Fact]
    public void ServiceCount_初始为零()
    {
        var manager = new AiServiceManager();

        Assert.Equal(0, manager.ServiceCount);
    }

    [Fact]
    public void Register_多个服务注册成功()
    {
        var manager = new AiServiceManager();
        manager.Register("svc-1", new TestClient(), 0.8, 0.2);
        manager.Register("svc-2", new TestClient(), 0.9, 0.3);

        Assert.Equal(2, manager.ServiceCount);
    }

    [Fact]
    public void LoadFromDirectory_目录不存在_创建目录并生成占位文件()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ams-aisvc-{Guid.NewGuid():N}");
        var dir = Path.Combine(root, "ai-services");

        var manager = new AiServiceManager();

        // 占位文件 apiKey 为空 → 不被注册 → 仍抛"AI 服务未配置"异常
        var ex = Assert.Throws<AiServicesNotConfiguredException>(() => manager.LoadFromDirectory(root));
        Assert.Contains("无有效 AI 服务", ex.Message);

        Assert.True(Directory.Exists(dir));
        Assert.True(File.Exists(Path.Combine(dir, "deepseek.example.json")));
        Assert.True(File.Exists(Path.Combine(dir, "qwen.example.json")));
        Assert.True(File.Exists(Path.Combine(dir, "volcengine.example.json")));

        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void LoadFromDirectory_目录为空_生成占位文件()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ams-aisvc-{Guid.NewGuid():N}");
        var dir = Path.Combine(root, "ai-services");
        Directory.CreateDirectory(dir);

        var manager = new AiServiceManager();

        var ex = Assert.Throws<AiServicesNotConfiguredException>(() => manager.LoadFromDirectory(root));
        Assert.Contains("无有效 AI 服务", ex.Message);

        Assert.True(File.Exists(Path.Combine(dir, "deepseek.example.json")));
        Assert.True(File.Exists(Path.Combine(dir, "qwen.example.json")));
        Assert.True(File.Exists(Path.Combine(dir, "volcengine.example.json")));

        // 占位文件含端点，用户填 apiKey 后即可初步使用
        var placeholder = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "deepseek.example.json"))) as JsonObject;
        Assert.NotNull(placeholder);
        Assert.Equal("", placeholder!["apiKey"]!.GetValue<string>());
        Assert.Equal("deepseek", placeholder["provider"]!.GetValue<string>());
        Assert.Equal(5, placeholder["quality"]!.GetValue<int>());
        Assert.Equal(5, placeholder["cost"]!.GetValue<int>());
        Assert.Contains("endpoint", placeholder.ToJsonString());

        Directory.Delete(root, recursive: true);
    }
}
