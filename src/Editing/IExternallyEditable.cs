namespace Orange.Ams.Editing;

/// <summary>
/// 外部可编辑接口--模块按需实现，提供"可变字段快照"的序列化/反序列化能力。
/// 与 <see cref="Orange.Ams.Serialization.IArchiveSerializable"/> 完全分离：
/// 归档语义是"重建"（含运行时对象内部记录 + 持久化字段），编辑语义是"应用新数据"（仅可变字段快照）。
/// 桥接层监视器经此接口取模块快照 -> 匹配编辑策略 -> 渲染编辑 UI -> 应用修改写回。
/// </summary>
/// <remarks>
/// writer/reader 模式：模块在 <see cref="WriteSnapshot"/> 中通过 writer 写可变字段，
/// 在 <see cref="ApplySnapshot"/> 中通过 reader 读取并应用新数据。快照含类型名（__type 字段）供策略注册表匹配。
/// </remarks>
public interface IExternallyEditable
{
    /// <summary>输出模块可变字段快照。模块实现应在开头调 <see cref="EditSnapshotWriter.WriteType"/> 写入类型名。</summary>
    EditSnapshotWriter WriteSnapshot();

    /// <summary>从快照应用新数据（编辑，非重建）。模块实现从 reader 读取字段并更新内部状态。</summary>
    void ApplySnapshot(EditSnapshotReader reader);
}
