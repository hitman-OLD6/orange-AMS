using Orange.Ams.AiService;
using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 音频上下文模块--动态创建的普通模块，每个加载的音频对应一个实例。
/// 实现 IContextContributor（phase 1 注入占位 message）+ IExtendedModalityContributor（phase 2 返回数据条目）+ IToolVisibilityContributor（贡献 CloseAudio 可见性）。
/// 仿照 ImageContextModule 的结构。
/// </summary>
[ContextContributor(211)]
public sealed class AudioContextModule : ModuleBase, IContextContributor, IExtendedModalityContributor, IToolVisibilityContributor
{
    /// <summary>音频原始数据。</summary>
    public byte[] AudioData { get; private set; }

    /// <summary>MIME 类型（如 "audio/mpeg"）。</summary>
    public string MimeType { get; private set; }

    /// <summary>与占位 message 关联的 GUID。</summary>
    public string ModalityGuid { get; private set; }

    /// <summary>文件绝对路径。</summary>
    public string FilePath { get; private set; }

    /// <summary>最新工具调用所在 ParseResultEntry 的 BuildId（用于上下文注入定位）。</summary>
    public string? LatestToolEntryBuildId { get; private set; }

    /// <summary>创建音频上下文模块。</summary>
    public AudioContextModule(string modalityGuid, byte[] data, string mimeType, string filePath)
    {
        ModalityGuid = modalityGuid ?? throw new ArgumentNullException(nameof(modalityGuid));
        AudioData = data ?? throw new ArgumentNullException(nameof(data));
        MimeType = mimeType ?? throw new ArgumentNullException(nameof(mimeType));
        FilePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
    }

    /// <summary>读档用无参构造（反射创建空壳）。</summary>
    internal AudioContextModule()
    {
        ModalityGuid = "";
        AudioData = Array.Empty<byte>();
        MimeType = "";
        FilePath = "";
    }

    /// <summary>更新最新工具调用所在 ParseResultEntry 的 BuildId。</summary>
    public void UpdateLatestToolEntryBuildId(string buildId)
    {
        LatestToolEntryBuildId = buildId ?? throw new ArgumentNullException(nameof(buildId));
    }

    /// <summary>
    /// Phase 1：注入占位 message（Author=User，空 content，Tags 含 modality_placeholder + GUID + modality_audio）。
    /// 优先 InsertAfter 到 conversation section 中对应 ParseResultEntry 之后，降级 Inject 到 document section。
    /// </summary>
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        var buildId = Guid.NewGuid().ToString();
        var fragment = new Fragment(buildId + "#f0", "");
        var message = new Message(buildId + "#placeholder", AuthorRole.User, new[] { fragment });
        message.Tags.Add("modality_placeholder");
        message.Tags.Add(ModalityGuid);
        message.Tags.Add("modality_audio");
        message.Owner = this;
        var entry = new SingleMessageEntry(buildId + "#entry", message);

        if (LatestToolEntryBuildId is not null && TryFindTargetInOperations(operations, LatestToolEntryBuildId))
        {
            operations.Add(new InsertAfterOperation("conversation", LatestToolEntryBuildId, entry));
        }
        else
        {
            operations.Add(new InjectOperation("document", entry));
        }

        return operations;
    }

    /// <summary>
    /// Phase 2：返回含音频数据的拓展模态条目。
    /// </summary>
    public IReadOnlyList<ExtendedModalityEntry>? Build(ContextContainer container, BuildContext context)
    {
        return new[]
        {
            new ExtendedModalityEntry(
                Guid.NewGuid().ToString(),
                AudioData,
                MimeType,
                ModalityGuid,
                typeof(IAudioCapable))
        };
    }

    /// <summary>贡献 CloseAudio 工具可见性。</summary>
    public IReadOnlyCollection<string> GetVisibleTools() => new[] { "basis_CloseAudio" };

    /// <summary>扫描操作容器，检查是否存在目标 BuildId 的 InjectOperation 到 conversation section。</summary>
    private static bool TryFindTargetInOperations(ContextOperationContainer operations, string targetBuildId)
    {
        foreach (var op in operations.Operations)
        {
            if (op is InjectOperation inject
                && inject.Section == "conversation"
                && inject.Entry.BuildId == targetBuildId)
            {
                return true;
            }
        }
        return false;
    }

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        writer.Write("modalityGuid", ModalityGuid);
        writer.Write("audioData", Convert.ToBase64String(AudioData));
        writer.Write("mimeType", MimeType);
        writer.Write("filePath", FilePath);
        writer.Write("latestToolEntryBuildId", LatestToolEntryBuildId ?? "");
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        ModalityGuid = reader.ReadString("modalityGuid");
        var base64 = reader.ReadString("audioData");
        AudioData = string.IsNullOrEmpty(base64) ? Array.Empty<byte>() : Convert.FromBase64String(base64);
        MimeType = reader.ReadString("mimeType");
        FilePath = reader.ReadString("filePath");
        var latestBuildId = reader.ReadString("latestToolEntryBuildId");
        LatestToolEntryBuildId = string.IsNullOrEmpty(latestBuildId) ? null : latestBuildId;
    }
}
