namespace Orange.Ams.AiService;

using Orange.Ams.Tools;

/// <summary>
/// AI 请求——发送给 AI 服务的完整请求数据。
/// </summary>
public sealed class AiRequest
{
    public IReadOnlyList<Message> Messages { get; }
    public IReadOnlyList<ToolFunction>? Tools { get; }
    public AiRequestOptions Options { get; }

    /// <summary>模态注册表--按模态接口类型分组的拓展模态条目列表，null 表示无模态内容。</summary>
    public IReadOnlyDictionary<Type, IReadOnlyList<ContainerEntry>>? ModalityRegistries { get; }

    public AiRequest(IReadOnlyList<Message> messages, AiRequestOptions options,
        IReadOnlyList<ToolFunction>? tools = null,
        IReadOnlyDictionary<Type, IReadOnlyList<ContainerEntry>>? modalityRegistries = null)
    {
        Messages = messages ?? throw new ArgumentNullException(nameof(messages));
        Options = options ?? throw new ArgumentNullException(nameof(options));
        Tools = tools;
        ModalityRegistries = modalityRegistries;
    }
}
