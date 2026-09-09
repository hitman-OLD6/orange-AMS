namespace Orange.Ams;

/// <summary>
/// 上下文贡献者接口——链式传递，返回值作为下一个贡献者的输入。
/// </summary>
public interface IContextContributor
{
    /// <summary>
    /// 构建上下文。接收当前操作容器和构建信息，返回处理后的操作容器。
    /// </summary>
    ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context);
}
