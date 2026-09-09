namespace Orange.Ams;

/// <summary>
/// 文件阅读窗口状态枚举。
/// 状态转换：Created -> Active（LoadWindow）/ Active <-> Stale（追踪成功/失败）。
/// </summary>
public enum FileWindowState
{
    /// <summary>刚创建，未加载内容。</summary>
    Created,

    /// <summary>已加载，内容注入上下文并自动追踪文件变更。</summary>
    Active,

    /// <summary>追踪失败，内容仍注入但附带失效警告。</summary>
    Stale,
}
