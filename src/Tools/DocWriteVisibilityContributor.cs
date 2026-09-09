namespace Orange.Ams.Tools;

/// <summary>
/// doc-write 工具可见性贡献者——主 agent 专用。
/// 在主 agent 专属注册点（<c>OrangeApp.RegisterMainAgentDelegationCapabilities</c>）注册到 ToolRegistry，
/// 使 doc-write 工具对主 agent 可见、子 agent 不可见。
/// 贡献者挂在 ToolRegistry 上、独立于 Role 切换，LPP 阶段切换后依然保持可见（不依赖 ExtraAllowedToolNames）。
/// </summary>
public sealed class DocWriteVisibilityContributor : IToolVisibilityContributor
{
    /// <summary>doc-write 包内工具全名。</summary>
    private static readonly IReadOnlyList<string> DocWriteTools = new[]
    {
        "doc-write_WriteDoc",
        "doc-write_ReplaceInDoc",
    };

    /// <inheritdoc />
    public IReadOnlyCollection<string> GetVisibleTools() => DocWriteTools;
}
