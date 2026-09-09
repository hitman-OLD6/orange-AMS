namespace Orange.Ams.Serialization;

/// <summary>
/// 存档 ID 格式化工具——统一 {agentId}#{version} 格式的生成与解析。
/// </summary>
internal static class ArchiveIdFormatter
{
    private const char Separator = '#';

    /// <summary>格式化存档 ID。</summary>
    public static string Format(Guid agentId, int version)
        => $"{agentId}{Separator}{version}";

    /// <summary>解析存档 ID。格式合法返回 true 并输出 agentId + version。</summary>
    public static bool TryParse(string archiveId, out Guid agentId, out int version)
    {
        agentId = default;
        version = 0;
        if (string.IsNullOrEmpty(archiveId))
            return false;
        var idx = archiveId.IndexOf(Separator);
        if (idx <= 0 || idx >= archiveId.Length - 1)
            return false;
        if (!Guid.TryParse(archiveId.AsSpan(0, idx), out agentId))
            return false;
        if (!int.TryParse(archiveId.AsSpan(idx + 1), out version))
            return false;
        return true;
    }
}
