namespace Orange.Ams.Editing;

/// <summary>
/// 外部删除接口--模块按需实现，提供"从所属 agent 删除自身"的能力。
/// 与 <see cref="IExternallyEditable"/> 平行（编辑 = 应用新数据，删除 = 注销自身）。
/// 桥接层监视器经此接口取可删除模块列表 -> 点击确认 -> 调 <see cref="DeleteSelf"/>。
/// </summary>
/// <remarks>
/// 类别约束（由 <see cref="Orange.Ams.Agent.GetDeletableModules"/> 扫描过滤 + 约定保证）：
/// 仅【普通模块】与【后端模块】应实现此接口。核心模块（agent 身份）、框架模块（基础设施）、
/// 桥接模块（宿主交互）不应实现。
/// 默认注销逻辑在 <see cref="Orange.Ams.ModuleBase.DeleteSelf"/>（虚方法）：
/// 实现类应 override 添加额外注销逻辑（如 <c>UnregisterExtendedModalityContributor</c>），
/// 最后调用 <c>base.DeleteSelf()</c> 完成基础注销。
/// </remarks>
public interface IExternallyDeletable
{
    /// <summary>
    /// 从所属 agent 删除自身（完整注销：上下文贡献者 + 工具可见性贡献者 + 容器移除）。
    /// 实现类 override 时应先处理自身特有资源（如子 agent 递归销毁），最后调 base.DeleteSelf()。
    /// </summary>
    void DeleteSelf();
}
