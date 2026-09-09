namespace Orange.Ams.Tools;

/// <summary>
/// 工具元数据来源类型（I2）——元数据携带的类型枚举，loader 按类型选择加载实现。
/// 本次仅 Reflection 有真实消费（内置工具扫描）；Script/Assembly 为 createTool 预留。
/// </summary>
public enum ToolSourceType
{
    /// <summary>内置反射扫描（[ToolFunction] + [ToolPackage] 特性，框架启动 / ScanAssembly）。</summary>
    Reflection,

    /// <summary>.csx 脚本编译产物（createTool 后续实现 loader）。</summary>
    Script,

    /// <summary>.dll 程序集加载（createTool 后续实现 loader）。</summary>
    Assembly,
}
