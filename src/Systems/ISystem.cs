namespace Orange.Ams;

/// <summary>
/// 机制基接口——所有 System 必须实现。
/// </summary>
public interface ISystem
{
    /// <summary>宿主模块引用。</summary>
    IModule Host { get; }

    /// <summary>所属 Agent 引用（agent 级对象，构造时绑定）。</summary>
    Agent Owner { get; }
}
