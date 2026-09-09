using System.Collections.Concurrent;
using System.Text.Json.Nodes;

using Orange.Ams.Context;
using Orange.Ams.Handles;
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
    // ===== 0. 阅读工具包常量（ADR 0042 阅读工具二次拆包）=====

    /// <summary>窗口化阅读包（原 file-read 改名；含 OpenFileWindow/AdjustFileWindow/CloseFileWindow）。</summary>
    public const string WindowReadPackage = "file-window";

    /// <summary>直接阅读包（传统文件阅读；含 ReadFile）。</summary>
    public const string DirectReadPackage = "file-read";

    /// <summary>
    /// 文件窗口启用开关（ADR 0042）：控制 file-window（窗口化）/file-read（直接阅读）二选一。
    /// true 启用窗口包、排除直接阅读包；false 反之。惰性冻结——首次可见性计算
    /// （<see cref="EnsureFileWindowEnabled"/>）时从最终合并配置拉取（此时全部 Remerge 已完成），
    /// 此后 agent 生命周期内不变；读档经 <see cref="ReadArchive"/> 从归档恢复（优先于惰性拉取）。
    /// </summary>
    public bool FileWindowEnabled { get; private set; }

    /// <summary>bool 是否已冻结（拉取或读档恢复后置 true，此后不再变化）。</summary>
    private bool _fileWindowEnabledFrozen;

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

    // ===== 5. tool 句柄归档元数据（S3/IQ5：键 = ToolCallId，与 _layers 并存）=====
    private readonly ConcurrentDictionary<string, ToolArchiveMetadata> _toolArchives = new(StringComparer.Ordinal);

    public ToolRegistryModule()
    {
        // 自身是第一个 provider（框架级全局静态工具）
        _providers.Add(this);
    }

    // ===== 句柄管理器引用（Q13c：单向依赖，生成即注册）=====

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
        RegistrySystem?.InvalidateVisibleToolsCache(); // ADR 0041：工具表变化，缓存失效
    }

    /// <summary>替换已注册的工具函数（不存在则添加）。用于宿主程序包装/拦截已注册工具。</summary>
    public void Replace(ToolFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        lock (_toolsLock)
        {
            _tools[function.Name] = function;
        }
        RegistrySystem?.InvalidateVisibleToolsCache(); // ADR 0041
    }

    /// <summary>按名称注销工具。不存在则静默返回（幂等）。</summary>
    public bool Unregister(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        bool removed;
        lock (_toolsLock)
        {
            removed = _tools.Remove(name);
        }
        if (removed)
            RegistrySystem?.InvalidateVisibleToolsCache(); // ADR 0041：工具表变化，缓存失效
        return removed;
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

    /// <summary>
    /// 惰性冻结文件窗口启用开关（ADR 0042，I1-a）：未冻结时从 Owner.Config.EnableFileWindow
    /// 拉取最终合并配置值并置冻结标记。时序假设：首次可见性计算（GetVisibleTools）必然晚于
    /// agent 的全部配置合并（构造 InitialMerge + 各新建路径最终 Remerge），故拉取到的即最终值。
    /// 读档路径经 <see cref="ReadArchive"/> 已恢复并冻结（优先于本方法，本方法直接返回）。
    /// </summary>
    internal void EnsureFileWindowEnabled()
    {
        if (_fileWindowEnabledFrozen)
            return;
        FileWindowEnabled = Owner?.Config?.EnableFileWindow ?? false;
        _fileWindowEnabledFrozen = true;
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
        RegistrySystem?.InvalidateVisibleToolsCache(); // ADR 0041：provider 变更（MCP/动态包）→ 工具表失效
    }

    /// <summary>注销工具提供者。</summary>
    public void UnregisterProvider(IToolProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (_providersLock)
        {
            _providers.Remove(provider);
        }
        RegistrySystem?.InvalidateVisibleToolsCache(); // ADR 0041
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
        RegistrySystem?.InvalidateVisibleToolsCache(); // ADR 0041：贡献者变更 → 工具表失效
    }

    /// <summary>注销工具可见性贡献者。</summary>
    public void UnregisterVisibilityContributor(IToolVisibilityContributor contributor)
    {
        ArgumentNullException.ThrowIfNull(contributor);
        lock (_visibilityLock)
        {
            _visibilityContributors.Remove(contributor);
        }
        RegistrySystem?.InvalidateVisibleToolsCache(); // ADR 0041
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

        // 归档目标注入（S3）：tool 句柄归档经 ToolRegistryModule 记录生成参数
        handle.ToolRegistry = this;

        // tool 句柄已由 AT.CreateToolHandle 申请即注册进句柄树字典，此处仅做 layer 分组。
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

    /// <summary>获取 layer 状态（供 DebugSystem 测试查看；AsyncExecTool 已封存）。</summary>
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

    // ===== tool 句柄归档元数据（S3/IQ5：记录 tool 生成参数，读档重建）=====

    /// <summary>记录 tool 生成参数元数据（ToolCallHandle.Archive 时经句柄方法调用，键 = ToolCallId）。</summary>
    internal void RecordToolArchive(ToolArchiveMetadata meta)
    {
        ArgumentNullException.ThrowIfNull(meta);
        _toolArchives[meta.ToolCallId] = meta;
    }

    /// <summary>按 tool 调用 id 查询归档元数据（读档重建）。找不到返回 null。</summary>
    internal ToolArchiveMetadata? TryGetToolArchive(string toolCallId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolCallId);
        return _toolArchives.TryGetValue(toolCallId, out var meta) ? meta : null;
    }

    /// <summary>枚举全部 tool 归档元数据（读档遍历重建）。</summary>
    internal IReadOnlyList<ToolArchiveMetadata> GetToolArchives()
    {
        return _toolArchives.Values.ToList().AsReadOnly();
    }

    /// <summary>清空全部 tool 归档元数据（重建完成清理）。</summary>
    internal void ClearToolArchives() => _toolArchives.Clear();

    /// <summary>
    /// 读档重建 tool 句柄入口（S3/IQ5c）——从归档元数据重建 ToolCallHandle 并注册到 layer。
    /// 1. 定位 ownerEntry：遍历 owner.Conversation.Entries，按 meta.OwnerEntryBuildId 匹配 ParseResultEntry；未找到 → 返回 null。
    /// 2. 复用 HandleManager.CreateToolHandle 申请（双层初始化阶段 1）。
    /// 3. 注册到 layer（RegisterToolCall 内部会注入归档目标 + 递增 TotalCount + 注册进句柄管理器）。
    /// 4. 返回句柄（执行由 S6 恢复编排触发：重新走 ExecuteLayer 或等效路径）。
    /// 重建成功后调用方负责 owner.ToolRegistry.ClearToolArchives()（或单条移除）。
    /// </summary>
    internal ToolCallHandle? RestoreToolHandle(ToolArchiveMetadata meta, Agent owner)
    {
        ArgumentNullException.ThrowIfNull(meta);
        ArgumentNullException.ThrowIfNull(owner);

        // 1. 定位 ownerEntry（OwnerEntryBuildId 从对话历史重新定位）
        var ownerEntry = owner.Conversation?.Entries
            .OfType<ParseResultEntry>()
            .FirstOrDefault(e => e.BuildId == meta.OwnerEntryBuildId);
        if (ownerEntry is null)
            return null; // 条目已被删/对话重建后不可定位，放弃恢复该 tool

        // 2. 经 AT 申请未初始化 ToolCallHandle（申请即注册，父句柄 = owner.MainHandle）
        var (handle, _) = owner.AgentTask!.CreateToolHandle(
            owner.MainHandle!,
            meta.ToolCallId,
            meta.FunctionName,
            meta.ArgumentsJson,
            ownerEntry,
            meta.Timeout,
            meta.Layer);

        // 3. 确定注册 layer：meta.Layer 缺失时分配新 layer 并回填到 handle.Layer
        //    （R4 适配：恢复编排经 handle.Layer 调 ExecuteLayer 触发执行；不依赖 meta.Layer 非空）
        var layerId = meta.Layer ?? AllocateLayer();
        if (meta.Layer is null)
            handle.Layer = layerId;

        // 4. 注册到 layer（递增 TotalCount + 注册进句柄管理器 + 注入归档目标）
        RegisterToolCall(layerId, handle);

        return handle;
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
    /// <remarks>
    /// 工具为共享实例（读档时由 ArchiveSystem 按 Role 白名单重新注册），WriteArchive 记录工具名（信息性）。
    /// 新增 toolArchives：tool 句柄归档元数据（生成参数，S3/IQ5）——与 toolNames 并存，读档重建 tool 句柄的依据。
    /// </remarks>
    protected override void WriteArchive(ArchiveWriter writer)
    {
        writer.Write("fileWindowEnabled", FileWindowEnabled);

        var names = new JsonArray();
        foreach (var tool in GetAll())
            names.Add(tool.Name);
        writer.Write("toolNames", names);

        // tool 生成参数归档（S3：存档时 tool 调用未结束，只记录参数，不做运行时状态）
        var archives = new JsonArray();
        foreach (var meta in GetToolArchives())
        {
            archives.Add(new JsonObject
            {
                ["toolCallId"] = meta.ToolCallId,
                ["functionName"] = meta.FunctionName,
                ["argumentsJson"] = meta.ArgumentsJson,
                ["timeoutTicks"] = meta.Timeout.Ticks,
                ["layer"] = meta.Layer,
                ["ownerEntryBuildId"] = meta.OwnerEntryBuildId,
            });
        }
        writer.Write("toolArchives", archives);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        // ADR 0042：从归档恢复文件窗口启用开关并冻结（优先于惰性拉取；旧档缺失键默认 false）
        FileWindowEnabled = reader.ReadBool("fileWindowEnabled");
        _fileWindowEnabledFrozen = true;

        if (reader.ReadArray("toolArchives") is { } archivesArr)
        {
            foreach (var node in archivesArr)
            {
                if (node is not JsonObject obj)
                    continue;
                var toolCallId = obj["toolCallId"]?.GetValue<string>();
                var functionName = obj["functionName"]?.GetValue<string>();
                var ownerEntryBuildId = obj["ownerEntryBuildId"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(toolCallId) || string.IsNullOrWhiteSpace(functionName) || string.IsNullOrWhiteSpace(ownerEntryBuildId))
                    continue;

                _toolArchives[toolCallId] = new ToolArchiveMetadata
                {
                    ToolCallId = toolCallId,
                    FunctionName = functionName,
                    ArgumentsJson = obj["argumentsJson"]?.GetValue<string>() ?? "{}",
                    Timeout = TimeSpan.FromTicks(obj["timeoutTicks"]?.GetValue<long>() ?? 0),
                    Layer = obj["layer"]?.GetValue<string>(),
                    OwnerEntryBuildId = ownerEntryBuildId,
                };
            }
        }
    }
}
