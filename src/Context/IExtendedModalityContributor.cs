namespace Orange.Ams;

/// <summary>
/// 拓展模态管理器接口--在上下文管理模块处注册的接口（区别于 IContextContributor），
/// 用于模态专属内容的上下文贡献。上下文构建机制在完成现有文本贡献者链式 Build 后（phase 2），
/// 调用所有已注册拓展模态管理器的 Build 方法，每个返回零或多个拓展模态条目。
/// </summary>
public interface IExtendedModalityContributor
{
    /// <summary>
    /// 构建拓展模态条目。接收 phase 1 产出的上下文容器（可查询已有条目定位），返回含模态数据的拓展模态条目列表。
    /// 返回 null 或空列表表示本次不贡献模态内容。
    /// </summary>
    /// <param name="container">phase 1 产出的上下文容器。</param>
    /// <param name="context">构建上下文。</param>
    IReadOnlyList<ExtendedModalityEntry>? Build(ContextContainer container, BuildContext context);
}
