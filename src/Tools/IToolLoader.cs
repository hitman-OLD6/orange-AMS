namespace Orange.Ams.Tools;

/// <summary>
/// 工具加载器——按元数据加载出执行逻辑（ToolFunction）。
/// 加载失败的（编译错误/类型不匹配/toolId 不一致等）抛 <see cref="ToolLoadException"/>（携带详细错误）。
/// 支持会话级加载：传入 <see cref="PackageLoadSession"/> 时，编译/加载产物进入该会话的 collectible ALC
/// （供 LoadToolPackage 事务性重载统一卸载）；未传时 loader 自行管理上下文（单发场景）。
/// </summary>
public interface IToolLoader
{
    /// <summary>
    /// 依据元数据加载执行逻辑。
    /// </summary>
    /// <param name="metadata">工具元数据（含源文件相对路径）。</param>
    /// <param name="session">可选加载会话（collectible ALC 载体）。</param>
    /// <returns>加载出的 ToolFunction。</returns>
    ToolFunction? Load(ToolMetadata metadata, PackageLoadSession? session = null);
}
