namespace Orange.Ams;

/// <summary>
/// 机制工厂接口——模块通过 CreateSystems() 自声明生成机制实例。
/// </summary>
public interface ISystemFactory<TSystem> where TSystem : class, ISystem
{
    /// <summary>创建机制实例并绑定到宿主模块。</summary>
    TSystem Create(IModule host);
}
