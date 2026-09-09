namespace Orange.Ams;

/// <summary>
/// 后端模块抽象基类——第五分类模块的专属基类，与 CoreModuleBase/FrameworkModuleBase/BridgeModuleBase 平行。
/// 委托后端的承载者，运行时多实例，挂载后生成专属 System。
/// 当前无额外成员，标记后端模块分类身份。
/// </summary>
public abstract class BackendModuleBase : ModuleBase
{
}
