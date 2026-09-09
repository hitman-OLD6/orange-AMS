namespace Orange.Ams.Handles;

/// <summary>
/// 归档意图（Archive Intent）——归档时表达"为何归档"，写入 agent 归档元数据（IQ2/IQ7 裁定），供诊断/重建参考。
/// 恢复语义统一由「步骤位置 StepId」承载（Q4 统一恢复模型），意图不再参与恢复分流。
/// </summary>
public enum ArchiveIntent
{
    /// <summary>终止：同步中止（全局 Stop / 超时）携带。</summary>
    StopTerminate,

    /// <summary>暂停续跑：异步中断（Prestop）携带。读档后断点续跑。</summary>
    PrestopSuspend,
}
