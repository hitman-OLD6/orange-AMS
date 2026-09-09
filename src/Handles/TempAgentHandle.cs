using Orange.Ams.Tools;

namespace Orange.Ams.Handles;

/// <summary>
/// 临时 agent 句柄（临时 agent 句柄）——grill 流程两个克隆 agent（临时父/验收者）的句柄类型。
/// 独立设计（R5）：
/// - 继承 <see cref="AgentHandle"/>，复用生命周期控制（超时计时）。
/// - 叶子节点（IQ-R5-3 裁定 a）：不参与句柄树递归归档/停止编排。
/// - 生命周期（IQ-R5-8 裁定 a）：正常销毁（DestroyTempParent/DestroyReviewer）走 <see cref="DisposeInternal"/>
///   释放不归档；临时父/验收者元数据由创建者 <c>GrillBackendModule</c> 序列化承载（不经句柄）。
/// - 宿主：生成它的子 agent（创建者），注册在创建者的句柄树（纳入句柄树）。
/// </summary>
public sealed class TempAgentHandle : AgentHandle
{
    /// <summary>克隆类型（TempParent=归档写元数据；Reviewer=归档 no-op）。</summary>
    public TempAgentCloneKind CloneKind { get; }

    /// <summary>
    /// 创建临时 agent 句柄。
    /// </summary>
    /// <param name="tempAgentId">临时 agent 的 Id（TargetAgentId 填充，纳入句柄树）。</param>
    /// <param name="cloneKind">克隆类型。</param>
    internal TempAgentHandle(Guid tempAgentId, TempAgentCloneKind cloneKind)
        : base($"temp-{cloneKind}:{tempAgentId:N}", backendSystem: null)
    {
        CloneKind = cloneKind;
        SetTargetAgentId(tempAgentId);
    }
}
