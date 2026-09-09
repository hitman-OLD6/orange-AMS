using System.Text.Json.Nodes;

using Orange.Ams.AiService;
using Orange.Ams.Serialization;
using Orange.Ams.Systems;

namespace Orange.Ams;

/// <summary>
/// AI 服务模块--框架模块，作为框架内 AI 服务功能注入 agent 的桥接层。
/// 归档序列化：持久化 EnableStreaming + RequestOptions + RetryPolicy（Manager 为共享对象，由框架在读档时注入）。
/// </summary>
public sealed class AiServiceModule : FrameworkModuleBase
{
    /// <summary>AI 服务管理器引用（框架全局单例，框架注入；读档时由 ArchiveSystem 注入）。</summary>
    public AiServiceManager Manager { get; internal set; }

    /// <summary>AI 服务选择机制（强类型属性）。</summary>
    public AiServiceSelectionSystem? SelectionSystem { get; private set; }

    /// <summary>API 请求机制（强类型属性）。</summary>
    public ApiRequestSystem? RequestSystem { get; private set; }

    /// <summary>agent 级默认请求参数。</summary>
    public AiRequestOptions RequestOptions { get; set; }

    /// <summary>agent 级重试策略。</summary>
    public AiRetryPolicy RetryPolicy { get; set; }

    /// <summary>是否启用流式输出（默认 false，保持现有行为不变）。</summary>
    public bool EnableStreaming { get; set; }

    public AiServiceModule(AiServiceManager manager)
    {
        Manager = manager ?? throw new ArgumentNullException(nameof(manager));
        RequestOptions = AiRequestOptions.Default;
        RetryPolicy = AiRetryPolicy.Default;
    }

    /// <summary>读档用无参构造（反射创建空壳，Manager 由 ArchiveSystem 注入）。</summary>
    internal AiServiceModule()
    {
        Manager = null!;
        RequestOptions = AiRequestOptions.Default;
        RetryPolicy = AiRetryPolicy.Default;
    }

    /// <summary>创建附着的 System：AiServiceSelectionSystem + ApiRequestSystem。</summary>
    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        SelectionSystem = new AiServiceSelectionSystem(this, owner);
        RequestSystem = new ApiRequestSystem(this, owner);
        yield return SelectionSystem;
        yield return RequestSystem;
    }

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        writer.Write("enableStreaming", EnableStreaming);
        writer.Write("requestOptions", new JsonObject
        {
            ["temperature"] = RequestOptions.Temperature,
            ["maxTokens"] = RequestOptions.MaxTokens,
            ["topP"] = RequestOptions.TopP,
        });
        writer.Write("retryPolicy", new JsonObject
        {
            ["maxRetries"] = RetryPolicy.MaxRetries,
            ["baseDelaySeconds"] = RetryPolicy.BaseDelaySeconds,
            ["maxDelaySeconds"] = RetryPolicy.MaxDelaySeconds,
        });
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        EnableStreaming = reader.ReadBool("enableStreaming");

        if (reader.ReadReader("requestOptions") is { } ro)
        {
            var temp = ro.ReadDouble("temperature", 0.7);
            var maxTokens = ro.ReadNullableInt("maxTokens");
            RequestOptions = new AiRequestOptions(temp, maxTokens, ro.ReadNullableDouble("topP"));
        }

        if (reader.ReadReader("retryPolicy") is { } rp)
        {
            var maxRetries = rp.ReadInt("maxRetries", 3);
            var baseDelay = rp.ReadDouble("baseDelaySeconds", 1);
            var maxDelay = rp.ReadDouble("maxDelaySeconds", 60);
            RetryPolicy = new AiRetryPolicy(maxRetries, baseDelay, maxDelay);
        }
    }
}
