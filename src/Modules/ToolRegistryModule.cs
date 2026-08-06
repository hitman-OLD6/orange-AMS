using System.Text.Json.Nodes;

using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 工具注册模块——框架模块。
/// 工具注册表 + 工具可见性贡献者注册表 + layer/Handle 管理 + 工具执行宿主。
/// ADR 0024：TrySignalLayer/HasIfWaitTrue/SignalPosted 已删除——唤醒判定由 RunFlowSystem 检查等待层表决定。
/// 归档序列化：工具为共享实例（读档时由 ArchiveSystem 按 Role 白名单重新注册），Serialize 记录工具名（信息性），Deserialize 空操作。
/// </summary>
public sealed class ToolRegistryModule : FrameworkModuleBase, IToolProvider
{
    // ===== 1. 工具注册表 =====
    private readonly Dictionary<string, ToolFunction> _tools = new();
    private readonly Lock _toolsLock = new();

    // ===== 2. 工具可见性贡献者注册表 =====
    private readonly List<IToolVisibilityContributor> _visibilityContributors = new();
    private readonly Lock _visibilityLock = new();

    // ===== 3. layer/Handle 管理 =====
    private readonly Dictionary<string, LayerState> _layers = new();
    private readonly Lock _layersLock = new();

    // ===== 4. 工具提供者列表 =====
    private readonly List<IToolProvider> _providers = new();
    private readonly Lock _providersLock = new();

    public ToolRegistryModule()
    {
        // 自身是第一个 provider（框架级全局静态工具）
        _providers.Add(this);
    }

    // ===== 强类型 System 属性 =====

    /// <summary>工具注册表机制（可见性聚合 + 工具查询出口）。</summary>
    public ToolRegistrySystem? RegistrySystem { get; private set; }

    /// <summary>工具执行机制。</summary>
    public ToolExecutionSystem? ExecutionSystem { get; private set; }

    // ===== 注册表 API =====

    /// <summary>注册工具函数。</summary>
    public void Register(ToolFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        lock (_toolsLock)
        {
            if (_tools.ContainsKey(function.Name))
                throw new InvalidOperationException($"工具 '{function.Name}' 已注册");
            _tools[function.Name] = function;
        }
    }

    /// <summary>替换已注册的工具函数（不存在则添加）。用于宿主程序包装/拦截已注册工具。</summary>
    public void Replace(ToolFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        lock (_toolsLock)
        {
            _tools[function.Name] = function;
        }
    }

    /// <summary>按名称注销工具。不存在则静默返回（幂等）。</summary>
    public bool Unregister(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_toolsLock)
        {
            return _tools.Remove(name);
        }
    }

    /// <summary>按名称查询工具（internal，供 ToolExecutionSystem 获取原始工具执行）。</summary>
    internal ToolFunction? Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_toolsLock)
        {
            return _tools.TryGetValue(name, out var func) ? func : null;
        }
    }

    /// <summary>获取所有已注册工具。</summary>
    public IReadOnlyList<ToolFunction> GetAll()
    {
        lock (_toolsLock)
        {
            return _tools.Values.ToList().AsReadOnly();
        }
    }

    // ===== IToolProvider 显式实现（只返回自身 type 1 工具）=====

    ToolFunction? IToolProvider.GetTool(string name) => Get(name);
    IReadOnlyList<ToolFunction> IToolProvider.GetAllTools() => GetAll();

    // ===== 框架工具拉取 =====

    /// <summary>从 FrameworkToolRegistry 全量拉取框架级全局静态工具注册到自身（不做白名单过滤）。</summary>
    public void LoadFrameworkTools()
    {
        foreach (var tool in FrameworkToolRegistry.GetAll())
        {
            // 跳过已注册的（如测试环境手动注册后重复拉取）
            if (Get(tool.Name) is null)
                Register(tool);
        }
    }

    // ===== Provider 管理 API =====

    /// <summary>注册工具提供者。与可见性贡献者独立维护。</summary>
    public void RegisterProvider(IToolProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (_providersLock)
        {
            _providers.Add(provider);
        }
    }

    /// <summary>注销工具提供者。</summary>
    public void UnregisterProvider(IToolProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (_providersLock)
        {
            _providers.Remove(provider);
        }
    }

    /// <summary>获取所有已注册 provider 的快照。</summary>
    public IReadOnlyList<IToolProvider> GetProviders()
    {
        lock (_providersLock)
        {
            return _providers.ToList().AsReadOnly();
        }
    }

    // ===== 多源查询（跨 provider 聚合出口，供 System 层使用）=====

    /// <summary>跨所有 provider 按名查找工具，返回 provider 列表中首个匹配。</summary>
    internal ToolFunction? GetToolFromAnyProvider(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_providersLock)
        {
            foreach (var provider in _providers)
            {
                var tool = provider.GetTool(name);
                if (tool is not null)
                    return tool;
            }
        }
        return null;
    }

    /// <summary>聚合所有 provider 的工具，按工具名去重（保留 provider 列表中首个匹配实例）。</summary>
    internal IReadOnlyList<ToolFunction> GetAllToolsFromAllProviders()
    {
        lock (_providersLock)
        {
            var seen = new HashSet<string>();
            var result = new List<ToolFunction>();
            foreach (var provider in _providers)
            {
                foreach (var tool in provider.GetAllTools())
                {
                    if (seen.Add(tool.Name))
                        result.Add(tool);
                }
            }
            return result.AsReadOnly();
        }
    }

    // ===== 可见性 API =====

    /// <summary>注册工具可见性贡献者。</summary>
    public void RegisterVisibilityContributor(IToolVisibilityContributor contributor)
    {
        ArgumentNullException.ThrowIfNull(contributor);
        lock (_visibilityLock)
        {
            _visibilityContributors.Add(contributor);
        }
    }

    /// <summary>注销工具可见性贡献者。</summary>
    public void UnregisterVisibilityContributor(IToolVisibilityContributor contributor)
    {
        ArgumentNullException.ThrowIfNull(contributor);
        lock (_visibilityLock)
        {
            _visibilityContributors.Remove(contributor);
        }
    }

    /// <summary>获取所有可见性贡献者。</summary>
    public IReadOnlyList<IToolVisibilityContributor> GetVisibilityContributors()
    {
        lock (_visibilityLock)
        {
            return _visibilityContributors.ToList().AsReadOnly();
        }
    }

    // ===== layer/Handle API =====

    /// <summary>分配新 layer，返回语义化 layerId（auto_ 前缀 + GUID 片段）。</summary>
    public string AllocateLayer()
    {
        lock (_layersLock)
        {
            string layerId = $"auto_{Guid.NewGuid().ToString("N")[..8]}";
            _layers[layerId] = new LayerState(); // TotalCount=0，后续 RegisterToolCall 递增（ADR 0026）
            return layerId;
        }
    }

    /// <summary>注册工具调用 Handle 到指定 layer（layer 不存在则创建）。递增 TotalCount（ADR 0026）。</summary>
    public void RegisterToolCall(string layerId, ToolCallHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        lock (_layersLock)
        {
            if (!_layers.TryGetValue(layerId, out var state))
            {
                state = new LayerState();
                _layers[layerId] = state;
            }
            state.Handles.Add(handle);
            state.TotalCount++;
        }
    }

    /// <summary>获取指定 layer 的所有 Handle。</summary>
    public IReadOnlyList<ToolCallHandle> GetLayerHandles(string layerId)
    {
        lock (_layersLock)
        {
            if (_layers.TryGetValue(layerId, out var state))
                return state.Handles.ToList().AsReadOnly();
            return Array.Empty<ToolCallHandle>();
        }
    }

    /// <summary>检查 layer 是否存在且所有 Handle 已完成（layer 不存在返回 true）。ADR 0026：改为计数判定。</summary>
    public bool IsLayerComplete(string layerId)
    {
        lock (_layersLock)
        {
            if (!_layers.TryGetValue(layerId, out var state))
                return true;
            return state.CompletedCount == state.TotalCount;
        }
    }

    /// <summary>获取 layer 状态（供 DebugSystem 测试查看 + AsyncExecTool 引用）。</summary>
    internal LayerState? GetLayerState(string layerId)
    {
        lock (_layersLock)
        {
            return _layers.TryGetValue(layerId, out var state) ? state : null;
        }
    }

    /// <summary>
    /// 递增 layer 的 CompletedCount（Handle 完成时调用，ADR 0026）。返回完成后的 (CompletedCount, TotalCount, IsAsync, OnLayerCompleted) 快照。
    /// OnLayerCompleted 在 lock 内读取，调用方应在 lock 外执行（避免死锁）。
    /// </summary>
    internal (int CompletedCount, int TotalCount, bool IsAsync, Action? OnLayerCompleted) IncrementCompleted(string layerId)
    {
        lock (_layersLock)
        {
            if (!_layers.TryGetValue(layerId, out var state))
                return (0, 0, false, null);
            state.CompletedCount++;
            return (state.CompletedCount, state.TotalCount, state.IsAsync, state.OnLayerCompleted);
        }
    }

    /// <summary>
    /// 设置 layer 的完成回调（供 AnswerComplete 延迟解除子 agent 阻塞）。
    /// 回调在层所有 Handle 完成、信号投递后由 ToolExecutionSystem 调用。
    /// </summary>
    internal void SetLayerCompletionCallback(string layerId, Action callback)
    {
        ArgumentNullException.ThrowIfNull(layerId);
        lock (_layersLock)
        {
            if (!_layers.TryGetValue(layerId, out var state))
            {
                state = new LayerState();
                _layers[layerId] = state;
            }
            state.OnLayerCompleted = callback;
        }
    }

    /// <summary>
    /// 设置 layer 的 IsAsync 标记（layer 不存在则创建，ADR 0027）。
    /// 供读档恢复编排（RestoreFlowState）在 RestorePendingAsync 前恢复异步标记，
    /// 确保新建的 LayerState.IsAsync 与存档一致（ToolExecutionSystem 按 IsAsync 决定信号投递）。
    /// </summary>
    internal void SetLayerAsync(string layerId, bool isAsync)
    {
        ArgumentNullException.ThrowIfNull(layerId);
        lock (_layersLock)
        {
            if (!_layers.TryGetValue(layerId, out var state))
            {
                state = new LayerState();
                _layers[layerId] = state;
            }
            state.IsAsync = isAsync;
        }
    }

    /// <summary>
    /// 是否存在未完成的阻塞 layer（ADR 0026，供 RunFlowSystem 控制权交换判定）。
    /// 阻塞 layer = !IsAsync && CompletedCount &lt; TotalCount。
    /// </summary>
    public bool HasPendingBlockingLayer()
    {
        lock (_layersLock)
        {
            foreach (var state in _layers.Values)
            {
                if (!state.IsAsync && state.CompletedCount < state.TotalCount)
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// 获取阻塞执行表快照（ADR 0027）。仅返回有 pending Handle 的 layer。
    /// 存档时由 AgentFlowModule.WriteArchive 调用，构建阻塞执行表写入存档。
    /// </summary>
    public IReadOnlyList<LayerSnapshot> GetLayerSnapshots()
    {
        var result = new List<LayerSnapshot>();
        lock (_layersLock)
        {
            foreach (var kv in _layers)
            {
                var layerId = kv.Key;
                var state = kv.Value;
                var pending = state.Handles
                    .Where(h => h.Phase != ToolCallPhase.Completed)
                    .Select(h => h.ToolCallId)
                    .ToList();
                if (pending.Count > 0)
                {
                    result.Add(new LayerSnapshot(layerId, state.IsAsync, pending.AsReadOnly()));
                }
            }
        }
        return result.AsReadOnly();
    }

    // ===== System 注册 =====

    /// <summary>创建附着的 System：ToolRegistrySystem + ToolExecutionSystem。</summary>
    public override IEnumerable<ISystem> CreateSystems(Agent owner)
    {
        RegistrySystem = new ToolRegistrySystem(this, owner);
        ExecutionSystem = new ToolExecutionSystem(this, owner);
        yield return RegistrySystem;
        yield return ExecutionSystem;
    }

    // ===== 归档序列化 =====

    /// <inheritdoc />
    /// <inheritdoc />
    /// <remarks>工具为共享实例（读档时由 ArchiveSystem 按 Role 白名单重新注册），WriteArchive 记录工具名（信息性），ReadArchive 空操作。</remarks>
    protected override void WriteArchive(ArchiveWriter writer)
    {
        var names = new JsonArray();
        foreach (var tool in GetAll())
            names.Add(tool.Name);
        writer.Write("toolNames", names);
    }
}
