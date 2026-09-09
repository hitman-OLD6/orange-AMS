using System.Runtime.Loader;

namespace Orange.Ams.Tools;

/// <summary>
/// 工具包加载会话（Q16-c 定稿）——一次加载操作（LoadToolPackage 调用 / CreateTool 校验）的载体。
/// 持有一个 collectible <see cref="AssemblyLoadContext"/>，会话内编译/加载的程序集全部进入该 ALC，
/// 便于整体卸载（重载时旧版本 Unload）。
/// 提交到 DynamicToolModule 后由模块持有；加载失败/被替换时调用 <see cref="Unload"/>。
/// </summary>
public sealed class PackageLoadSession : IDisposable
{
    private readonly AssemblyLoadContext _alc = new AssemblyLoadContext("ams-toolpkg", isCollectible: true);
    private readonly List<ToolFunction> _tools = new();

    /// <summary>会话内已加载的工具执行逻辑。</summary>
    public IReadOnlyList<ToolFunction> Tools => _tools;

    /// <summary>会话的 collectible ALC（loader 编译/加载产物入口）。</summary>
    internal AssemblyLoadContext Alc => _alc;

    /// <summary>记录一个已加载工具。</summary>
    internal void AddTool(ToolFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        _tools.Add(function);
    }

    /// <summary>卸载整个会话（collectible ALC Unload）。幂等。</summary>
    public void Unload()
    {
        try
        {
            _alc.Unload();
        }
        catch
        {
            // Unload 后程序集引用未完全释放时的异常不向上抛（GC 兜底回收）
        }
    }

    public void Dispose() => Unload();
}
