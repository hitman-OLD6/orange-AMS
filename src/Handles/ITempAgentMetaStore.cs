namespace Orange.Ams.Handles;

/// <summary>
/// 临时 agent 句柄元数据存储（R5/IQ-R5-2 裁定 a）——由创建者 agent 的 <c>GrillBackendModule</c> 实现。
/// 归档时经 <see cref="TempAgentHandle.Archive"/> 写（仅临时父），读档时读档编排查询，
/// 重建成功后清除（元数据为"重建消费式"数据，消费即移除）。
/// </summary>
public interface ITempAgentMetaStore
{
    /// <summary>保存临时 agent 句柄元数据（归档时调用；重复写覆盖，幂等）。</summary>
    void SaveTempAgentMeta(TempAgentArchiveMetadata meta);

    /// <summary>查询临时 agent 句柄元数据（读档时调用）。无元数据（临时 agent 已销毁）返回 null。</summary>
    TempAgentArchiveMetadata? TryGetTempAgentMeta();

    /// <summary>清除临时 agent 句柄元数据（读档重建成功后调用）。</summary>
    void ClearTempAgentMeta();
}
