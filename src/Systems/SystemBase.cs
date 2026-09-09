namespace Orange.Ams;

/// <summary>
/// 机制抽象基类——提供 Host 和 Owner 默认实现。
/// </summary>
public abstract class SystemBase : ISystem
{
    /// <summary>宿主模块引用。</summary>
    public IModule Host { get; }

    /// <summary>所属 Agent 引用（agent 级对象，构造时绑定）。</summary>
    public Agent Owner { get; }

    /// <summary>
    /// 创建机制实例，绑定到指定宿主模块和 Agent。
    /// </summary>
    protected SystemBase(IModule host, Agent owner)
    {
        Host = host;
        Owner = owner ?? throw new ArgumentNullException(nameof(owner));
    }
}
