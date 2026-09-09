namespace Orange.Ams;

/// <summary>
/// 模块基接口——所有模块必须实现。
/// </summary>
public interface IModule
{
    /// <summary>模块类型标识，默认返回运行时类型名称。</summary>
    string ModuleTypeId { get; }

    /// <summary>
    /// 模块实例标识——全局唯一，格式 {agentId}/{ModuleTypeId}/{guid前8位}。
    /// 注册到 Agent 后方可访问（需 Owner.Id），首次访问惰性生成；存档/读档时保留。
    /// </summary>
    string InstanceId { get; }

    /// <summary>所属 Agent 容器引用。</summary>
    Agent? Owner { get; }
}
