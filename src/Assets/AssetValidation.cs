namespace Orange.Ams.Assets;

/// <summary>校验严重级别。</summary>
public enum AssetIssueLevel
{
    /// <summary>可忽略：剔除问题数据，其余正常加载。</summary>
    Warning,
    /// <summary>错误：禁用问题资产条目（如委托），其余继续。</summary>
    Error,
    /// <summary>致命：不可恢复，中断该资产加载。</summary>
    Fatal,
}

/// <summary>加载问题记录。</summary>
public sealed record AssetIssue(
    AssetIssueLevel Level,
    string Message,
    string AssetId,
    string? ItemId);

/// <summary>加载结果：失败详情 + 是否中断。</summary>
public sealed class AssetLoadResult
{
    /// <summary>整体是否成功（无 Fatal）。</summary>
    public bool Succeeded { get; set; }

    /// <summary>严格模式版本号冲突，需重启后重新加载。</summary>
    public bool NeedsRestart { get; set; }

    /// <summary>加载过程中产生的问题列表。</summary>
    public List<AssetIssue> Issues { get; } = new();

    /// <summary>本次加载实际装载的 Role 定义（去重后）。</summary>
    public List<RoleDefinition> LoadedRoles { get; } = new();

    /// <summary>本次加载实际装载的委托定义（去重后）。</summary>
    public List<DelegationDefinition> LoadedDelegations { get; } = new();

    /// <summary>本次加载实际装载的汇报定义（去重后）。</summary>
    public List<ReportDefinition> LoadedReports { get; } = new();
}
