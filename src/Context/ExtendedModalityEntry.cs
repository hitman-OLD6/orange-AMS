namespace Orange.Ams;

using Orange.Ams.AiService;

/// <summary>
/// 拓展模态条目--容器条目子类，承载模态专属数据（如图片/音频的原始 byte[] + MIME 类型）。
/// 由模态上下文模块在上下文构建第二阶段产出。占位 message 携带 GUID，与 phase 1 注入的占位 message 通过 GUID 关联。
/// </summary>
public sealed class ExtendedModalityEntry : ContainerEntry
{
    /// <summary>模态原始数据。</summary>
    public byte[] Data { get; }

    /// <summary>MIME 类型（如 "image/png"）。</summary>
    public string MimeType { get; }

    /// <summary>与占位 message 关联的 GUID。</summary>
    public string ModalityGuid { get; }

    /// <summary>对应的模态接口类型（typeof(IVisionCapable) / typeof(IAudioCapable)）。</summary>
    public Type ModalityInterfaceType { get; }

    /// <summary>
    /// 创建拓展模态条目。
    /// </summary>
    public ExtendedModalityEntry(string buildId, byte[] data, string mimeType, string modalityGuid, Type modalityInterfaceType)
        : base(buildId)
    {
        Data = data ?? throw new ArgumentNullException(nameof(data));
        MimeType = mimeType ?? throw new ArgumentNullException(nameof(mimeType));
        ModalityGuid = modalityGuid ?? throw new ArgumentNullException(nameof(modalityGuid));
        ModalityInterfaceType = modalityInterfaceType ?? throw new ArgumentNullException(nameof(modalityInterfaceType));
    }

    /// <summary>
    /// 构造占位 message：Author=User，空 content Fragment，Tags 含 "modality_placeholder" + ModalityGuid。
    /// </summary>
    public override IReadOnlyList<Message> ToMessages()
    {
        var buildId = Guid.NewGuid().ToString();
        var fragment = new Fragment(buildId + "#f0", "");
        var message = new Message(buildId + "#placeholder", AuthorRole.User, new[] { fragment });
        message.Tags.Add("modality_placeholder");
        message.Tags.Add(ModalityGuid);
        return new[] { message }.AsReadOnly();
    }
}
