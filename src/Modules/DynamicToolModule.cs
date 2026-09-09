using System.Text.Json.Nodes;

using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 动态工具注册表——Agent 级普通模块（按需创建），存储动态生成/注册的工具（工具包加载落点）。
/// 实现 IToolProvider + IToolVisibilityContributor。
/// 工具包经 <see cref="ToolPackageService.LoadPackage"/> 预加载后由 <see cref="ReplacePackage"/> 事务提交。
/// 可见性（I7 修正）：加载即可见——GetVisibleTools 返回本模块已加载的全部工具名（无显式启用工具）。
/// 归档：持久化"已加载包列表"（执行逻辑不可序列化，读档后经 <see cref="RestoreLoadedPackages"/> 重新加载）。
/// 创建时由调用方调 agent.ToolRegistry.RegisterProvider(module) + RegisterVisibilityContributor(module) 注册。
/// </summary>
public sealed class DynamicToolModule : ModuleBase, IToolProvider, IToolVisibilityContributor
{
    private readonly Dictionary<string, ToolFunction> _tools = new();
    private readonly Dictionary<string, PackageLoadSession> _packages = new(); // packageId -> 激活会话（含 collectible ALC）
    private readonly Lock _lock = new();

    /// <summary>读档恢复的已加载包列表（执行逻辑不序列化，读档后重新加载）。</summary>
    private readonly List<string> _archivedPackages = new();

    /// <summary>注册单个工具，重复名抛 InvalidOperationException。</summary>
    public void Register(ToolFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        lock (_lock)
        {
            if (_tools.ContainsKey(function.Name))
                throw new InvalidOperationException($"工具 '{function.Name}' 已注册到 DynamicToolModule");
            _tools[function.Name] = function;
        }
    }

    /// <summary>按名注销工具。不存在静默返回 false（幂等）。</summary>
    public bool Unregister(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_lock)
        {
            return _tools.Remove(name);
        }
    }

    /// <summary>
    /// 事务提交：整体替换一个包的执行逻辑（Q16 定稿）——卸载旧包全部工具 + 卸载旧会话 ALC，
    /// 注册新工具 + 记录新会话。仅 LoadToolPackage 预加载全部成功后调用（失败路径不触碰模块）。
    /// </summary>
    public void ReplacePackage(string packageId, IReadOnlyList<ToolFunction> functions, PackageLoadSession session)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentNullException.ThrowIfNull(functions);
        ArgumentNullException.ThrowIfNull(session);
        lock (_lock)
        {
            // 1. 卸载旧包工具（按 Package 过滤）
            foreach (var name in _tools.Where(kv => kv.Value.Package == packageId).Select(kv => kv.Key).ToList())
                _tools.Remove(name);

            // 2. 卸载旧会话（collectible ALC）
            if (_packages.Remove(packageId, out var oldSession))
                oldSession.Unload();

            // 3. 注册新工具
            foreach (var function in functions)
            {
                if (_tools.ContainsKey(function.Name))
                    throw new InvalidOperationException($"工具 '{function.Name}' 已注册到 DynamicToolModule");
                _tools[function.Name] = function;
            }

            // 4. 记录新会话
            _packages[packageId] = session;
        }
    }

    /// <summary>卸载整个包（工具 + 会话 ALC）。幂等，包未加载返回 false。</summary>
    public bool UnloadPackage(string packageId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        lock (_lock)
        {
            var removed = false;
            foreach (var name in _tools.Where(kv => kv.Value.Package == packageId).Select(kv => kv.Key).ToList())
            {
                _tools.Remove(name);
                removed = true;
            }
            if (_packages.Remove(packageId, out var session))
            {
                session.Unload();
                removed = true;
            }
            return removed;
        }
    }

    /// <summary>包是否已加载到本模块。</summary>
    public bool IsPackageLoaded(string packageId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        lock (_lock)
        {
            return _packages.ContainsKey(packageId);
        }
    }

    /// <summary>获取包内已加载工具全名（包未加载返回空列表）。</summary>
    public IReadOnlyList<string> GetPackageToolNames(string packageId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        lock (_lock)
        {
            return _tools.Values.Where(fn => fn.Package == packageId).Select(fn => fn.Name).ToList().AsReadOnly();
        }
    }

    /// <summary>
    /// 扫描工具包并注册其全部 tool（旧兼容入口）——从 ToolPackageRegistry 读包内工具元数据，
    /// 逐个调元数据 Load()（loader 模式），加载成功（非 null）的注册到本模块。
    /// loader 未注册 / 加载失败（ToolLoadException 等）跳过并计数未加载。
    /// 事务性加载（LoadToolPackage 重载）请走 ToolPackageService.LoadPackage + CommitPackage。
    /// </summary>
    /// <returns>统计 (包内工具总数, 实际加载注册数)。</returns>
    public (int Total, int Loaded) ScanPackage(string packageId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        if (!ToolPackageRegistry.IsPackageRegistered(packageId))
            throw new InvalidOperationException($"工具包未注册: {packageId}");

        var tools = ToolPackageRegistry.GetPackageTools(packageId);
        int loaded = 0;
        foreach (var metadata in tools)
        {
            try
            {
                var function = metadata.Load();
                if (function is null)
                    continue;
                Register(function);
                loaded++;
            }
            catch (ToolLoadException)
            {
                // 加载失败（编译错误等）跳过
            }
        }
        return (tools.Count, loaded);
    }

    // ===== IToolProvider =====

    public ToolFunction? GetTool(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_lock)
        {
            return _tools.TryGetValue(name, out var func) ? func : null;
        }
    }

    public IReadOnlyList<ToolFunction> GetAllTools()
    {
        lock (_lock)
        {
            return _tools.Values.ToList().AsReadOnly();
        }
    }

    // ===== IToolVisibilityContributor（I7 修正：加载即可见）=====

    public IReadOnlyCollection<string> GetVisibleTools()
    {
        lock (_lock)
        {
            return _tools.Count > 0 ? _tools.Keys.ToArray() : Array.Empty<string>();
        }
    }

    public IReadOnlyCollection<string> GetExcludedTools() => Array.Empty<string>();

    // ===== 归档/读档（G2/I6-b：记录已加载包，读档后重新加载）=====

    protected override void WriteArchive(ArchiveWriter writer)
    {
        var loadedPackages = new JsonArray();
        lock (_lock)
        {
            foreach (var packageId in _packages.Keys)
                loadedPackages.Add(packageId);
        }
        writer.Write("loadedPackages", loadedPackages);
    }

    protected override void ReadArchive(ArchiveReader reader)
    {
        _archivedPackages.Clear();
        if (reader.ReadArray("loadedPackages") is { } arr)
        {
            foreach (var item in arr)
            {
                if (item?.GetValue<string>() is { } packageId)
                    _archivedPackages.Add(packageId);
            }
        }
    }

    /// <summary>是否有待恢复的包（读档后 RestoreLoadedPackages 调用前为 true）。</summary>
    internal bool HasPendingRestore => _archivedPackages.Count > 0;

    /// <summary>
    /// 读档后重新加载已归档的包（每个 agent 加载时单独编译，I7 定稿）。失败容忍：
    /// 单个包加载失败记录告警并跳过，不阻塞 Agent 恢复。完成后清空待恢复列表。
    /// </summary>
    public void RestoreLoadedPackages()
    {
        List<string> pending;
        lock (_lock)
        {
            pending = _archivedPackages.ToList();
            _archivedPackages.Clear();
        }

        foreach (var packageId in pending)
        {
            try
            {
                var session = ToolPackageService.LoadPackage(packageId, out var errors);
                if (session is null)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[DynamicToolModule] 包 '{packageId}' 读档恢复加载失败: {string.Join("; ", errors)}");
                    continue;
                }
                var manifest = ToolPackageStore.Load(packageId);
                if (manifest is null)
                {
                    session.Unload();
                    System.Diagnostics.Debug.WriteLine($"[DynamicToolModule] 包 '{packageId}' 读档恢复失败: manifest 缺失");
                    continue;
                }
                ToolPackageService.CommitPackage(packageId, manifest, session, this);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[DynamicToolModule] 包 '{packageId}' 读档恢复失败: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }
}
