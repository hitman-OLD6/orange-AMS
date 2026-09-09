namespace Orange.Ams.AiService;

using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// AI 服务管理器--框架内管理所有已注册 AI 服务的容器与调度入口。
/// 持有 AI 服务注册表 + [令牌映射表](#令牌映射表tokenmappingtable)，提供 AI 服务的注册、查询与内部托管分配。
/// 框架级对象，非模块。构造函数仅做轻量工作（扫描 provider 类型）。
/// </summary>
public sealed class AiServiceManager
{
    private readonly Dictionary<string, Type> _providerClientTypes;
    private readonly ConcurrentDictionary<string, ServiceEntry> _services = new();

    // 令牌映射表（双向索引，token→服务 全局 1对1）
    private readonly ConcurrentDictionary<Guid, TokenEntry> _tokenToService = new();
    private readonly ConcurrentDictionary<string, Guid> _serviceToToken = new();
    private readonly object _tokenLock = new();

    // 注册顺序（递增序号，用于同分 tie-break「按注册顺序取首个」）
    private int _nextOrder;

    // 令牌 30 分钟无请求释放
    private const double TokenTtlMinutes = 30.0;

    /// <summary>时钟源（测试钩子，默认 UtcNow）。</summary>
    internal Func<DateTimeOffset> Clock = () => DateTimeOffset.UtcNow;

    public AiServiceManager()
    {
        _providerClientTypes = ScanProviderClientTypes();
    }

    /// <summary>已注册服务数量。</summary>
    public int ServiceCount => _services.Count;

    /// <summary>查询服务信息。</summary>
    public AiServiceInfo? GetServiceInfo(string serviceId)
    {
        if (_services.TryGetValue(serviceId, out var entry))
            return entry.Service.ToInfo();
        return null;
    }

    /// <summary>
    /// 从目录加载 AI 服务配置（json 文件）。目录不存在或为空时自动生成占位配置文件供用户参考。
    /// </summary>
    /// <param name="amsRoot">AMS 根目录（ai-services 的父目录）。由 OrangeApp.Initialize 传入 amsRootDirectory。</param>
    public void LoadFromDirectory(string amsRoot)
    {
        var dir = Path.Combine(amsRoot, "ai-services");
        if (!Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
            GeneratePlaceholderConfigs(dir);
        }
        else if (Directory.GetFiles(dir, "*.json").Length == 0)
        {
            GeneratePlaceholderConfigs(dir);
        }

        // 递归扫描可用区（跳过 disable 目录）
        var files = AiServiceDirectoryScanner.EnumerateServiceFiles(amsRoot).Available;
        var newServices = new Dictionary<string, ServiceEntry>();
        foreach (var file in files)
        {
            try { LoadFileInto(file.FilePath, newServices); }
            catch (DuplicateAiServiceIdException)
            {
                throw; // 重名 fast-fail，穿透跳过逻辑
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[警告] 跳过 AI 服务配置 {file.FilePath}: {ex.Message}");
            }
        }

        if (newServices.Count == 0)
            throw new AiServicesNotConfiguredException(
                "无有效 AI 服务，启动失败：请在 ai-services 目录配置 AI 服务（参考自动生成的 *.example.json）");

        // 成功 -> 替换（初始化时 _services 为空，仍保持一致写法）
        _services.Clear();
        foreach (var (id, entry) in newServices)
            _services[id] = entry;
    }

    /// <summary>
    /// 原地重建（AI 服务重载）：重新递归扫描加载。先构建临时新服务集，成功才清空替换旧池；
    /// 新服务集为空时抛 <see cref="AiServicesNotConfiguredException"/> 且不替换旧池（失败保留旧配置）。
    /// 替换后清空冷却状态与[令牌映射表](#令牌映射表tokenmappingtable)（重载 = 全新状态）。运行中 agent 引用同一实例，自动生效。
    /// </summary>
    public void ReloadFromDirectory(string amsRoot)
    {
        var files = AiServiceDirectoryScanner.EnumerateServiceFiles(amsRoot).Available;
        var newServices = new Dictionary<string, ServiceEntry>();
        foreach (var file in files)
        {
            try { LoadFileInto(file.FilePath, newServices); }
            catch (DuplicateAiServiceIdException)
            {
                throw; // 重名 fast-fail，穿透跳过逻辑（保留旧配置）
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[警告] 跳过 AI 服务配置 {file.FilePath}: {ex.Message}");
            }
        }

        if (newServices.Count == 0)
            throw new AiServicesNotConfiguredException(
                "无有效 AI 服务：请在 ai-services 目录配置 AI 服务（参考自动生成的 *.example.json）");

        // 成功 -> 替换旧池
        _services.Clear();
        foreach (var (id, entry) in newServices)
            _services[id] = entry;

        // 清空冷却状态与令牌映射表
        lock (_tokenLock)
        {
            _tokenToService.Clear();
            _serviceToToken.Clear();
        }
    }

    /// <summary>
    /// 为所有已注册 provider 生成占位配置文件（&lt;provider&gt;.example.json，含通用字段默认值 + client 特有字段默认值）。
    /// 文件已存在则跳过（幂等）；生成失败仅打警告，不阻塞加载。
    /// </summary>
    private void GeneratePlaceholderConfigs(string dir)
    {
        foreach (var (provider, clientType) in _providerClientTypes)
        {
            try
            {
                var filePath = Path.Combine(dir, $"{provider}.example.json");
                if (File.Exists(filePath))
                    continue;

                var client = (IAiServiceClient)Activator.CreateInstance(clientType)!;
                var config = new JsonObject
                {
                    ["serviceId"] = provider,
                    ["provider"] = provider,
                    ["quality"] = 5,
                    ["cost"] = 5,
                    ["cachePreferring"] = false,
                    ["apiKey"] = ""
                };
                foreach (var (key, value) in client.GetDefaultConfig())
                    config[key] = value?.DeepClone();

                File.WriteAllText(filePath, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[警告] 生成 AI 服务占位配置失败 ({provider}): {ex.Message}");
            }
        }
    }

    /// <summary>手动注册服务（测试用）。</summary>
    public void Register(string serviceId, IAiServiceClient client, double quality, double cost, bool cachePreferring = false)
    {
        if (_services.ContainsKey(serviceId))
            throw new DuplicateAiServiceIdException($"AI 服务 serviceId 重复：'{serviceId}'（已手动注册同名服务）");
        var service = new AiService(serviceId, client, quality, cost, cachePreferring);
        _services[serviceId] = new ServiceEntry(service, AiServiceState.Available, Interlocked.Increment(ref _nextOrder), null);
    }

    /// <summary>获取可用服务池（状态 Available 且未冷却、未被独占），按注册顺序。</summary>
    internal List<AiService> GetAvailableServices()
    {
        HashSet<string> exclusiveIds;
        lock (_tokenLock)
        {
            exclusiveIds = _tokenToService.Values
                .Where(e => e.IsExclusive)
                .Select(e => e.ServiceId)
                .ToHashSet();
        }
        return EnumerateAvailableOrdered()
            .Where(s => !exclusiveIds.Contains(s.ServiceId))
            .ToList();
    }

    /// <summary>设置服务冷却。</summary>
    internal void SetCooldown(string serviceId, TimeSpan duration)
    {
        if (_services.TryGetValue(serviceId, out var entry))
        {
            entry.State = AiServiceState.CoolingDown;
            entry.CooldownUntil = DateTimeOffset.UtcNow + duration;
        }
    }

    /// <summary>标记服务永久不可用。</summary>
    internal void SetPermanentlyUnavailable(string serviceId)
    {
        if (_services.TryGetValue(serviceId, out var entry))
        {
            entry.State = AiServiceState.PermanentlyUnavailable;
            entry.CooldownUntil = null;
        }
    }

    /// <summary>
    /// 申请路由令牌：按关键词在候选集内选服务，建立 token→服务 映射（1对1，接管旧 token）。
    /// 三段筛选（I4）：①候选集（最强=全局含独占；非最强=可用池优先无缓存，全有缓存才取有缓存）；
    /// ②关键词选择 + tie-break 注册顺序；③独占决策（服务||role 缓存优先）；④建立映射。
    /// </summary>
    /// <returns>新令牌；无可用服务时返回 null。</returns>
    internal Guid? AcquireToken(string roleId, string agentId, RoutingKeyword keyword, bool cachePreferring,
        IReadOnlySet<Type>? requiredModalities = null)
    {
        // Q12：最强关键词强制缓存优先=false（每次重选 vs 独占稳定持有矛盾）
        if (keyword == RoutingKeyword.Max)
            cachePreferring = false;

        // I2：惰性释放 30 分钟无请求的过期映射
        ReleaseExpiredTokens();

        // 按注册顺序枚举所有 Available 服务（含独占），含冷却恢复检查
        var available = EnumerateAvailableOrdered();
        if (requiredModalities is { Count: > 0 })
            available = available.Where(s => requiredModalities.IsSubsetOf(s.ModalityCapabilities)).ToList();
        if (available.Count == 0)
            return null;

        // 快照令牌映射（候选集构建用，避免 lock 内 LINQ）
        HashSet<string> exclusiveIds;
        HashSet<string> cachedIds;
        lock (_tokenLock)
        {
            exclusiveIds = _tokenToService.Values
                .Where(e => e.IsExclusive)
                .Select(e => e.ServiceId)
                .ToHashSet();
            cachedIds = _serviceToToken.Keys.ToHashSet();
        }

        // 可用服务池（非独占）
        var pool = available.Where(s => !exclusiveIds.Contains(s.ServiceId)).ToList();

        // ① 候选集 + ② 关键词选择
        AiService? pick;
        if (keyword == RoutingKeyword.Max)
        {
            // 最强：全局（含独占）质量最高
            pick = available.MaxBy(s => s.Quality);
        }
        else
        {
            if (pool.Count == 0)
                return null;

            // 优先无缓存，全有缓存才取有缓存（R6）
            var uncached = pool.Where(s => !cachedIds.Contains(s.ServiceId)).ToList();
            var candidates = uncached.Count > 0 ? uncached : pool;

            switch (keyword)
            {
                case RoutingKeyword.HighQuality:
                    // 池内所有质量 <5 → 等效最强（仅升级选择范围为全局，cachePreferring 保持 role 声明）
                    if (pool.All(s => s.Quality < 5))
                        pick = available.MaxBy(s => s.Quality);
                    else
                        pick = candidates.MaxBy(s => s.Quality);
                    break;
                case RoutingKeyword.Value:
                    pick = candidates.MaxBy(s => s.Quality - s.Cost);
                    break;
                case RoutingKeyword.Cheapest:
                    pick = candidates.MinBy(s => s.Cost);
                    break;
                default:
                    return null;
            }
        }

        if (pick is null)
            return null;

        // ③ 独占决策
        bool exclusive = pick.CachePreferring || cachePreferring;

        // ④ 建立映射（1对1，接管旧 token）
        var token = Guid.NewGuid();
        lock (_tokenLock)
        {
            if (_serviceToToken.TryGetValue(pick.ServiceId, out var oldToken))
            {
                _tokenToService.TryRemove(oldToken, out _); // 接管：删旧 token
            }
            _tokenToService[token] = new TokenEntry(pick.ServiceId, Clock(), exclusive);
            _serviceToToken[pick.ServiceId] = token;
        }
        return token;
    }

    /// <summary>查询令牌对应的服务。令牌不存在或映射已释放时返回 null。</summary>
    internal AiService? GetServiceByToken(Guid token)
    {
        if (_tokenToService.TryGetValue(token, out var entry)
            && _services.TryGetValue(entry.ServiceId, out var svcEntry))
        {
            return svcEntry.Service;
        }
        return null;
    }

    /// <summary>滑动窗口：请求成功后重置令牌的 LastUsedAt。</summary>
    internal void TouchToken(Guid token)
    {
        lock (_tokenLock)
        {
            if (_tokenToService.TryGetValue(token, out var entry))
                _tokenToService[token] = entry with { LastUsedAt = Clock() };
        }
    }

    /// <summary>删除令牌映射（服务出错 / role 切换 / 接管时调用）。</summary>
    internal void RemoveToken(Guid token)
    {
        lock (_tokenLock)
        {
            if (_tokenToService.TryRemove(token, out var entry))
                _serviceToToken.TryRemove(entry.ServiceId, out _);
        }
    }

    /// <summary>按注册顺序枚举所有 Available 服务（含冷却恢复检查，含独占）。</summary>
    private List<AiService> EnumerateAvailableOrdered()
    {
        var now = DateTimeOffset.UtcNow;
        var result = new List<AiService>();
        foreach (var entry in _services.Values.OrderBy(e => e.Order))
        {
            if (entry.State == AiServiceState.CoolingDown
                && entry.CooldownUntil.HasValue
                && now >= entry.CooldownUntil.Value)
            {
                entry.State = AiServiceState.Available;
                entry.CooldownUntil = null;
            }
            if (entry.State == AiServiceState.Available)
                result.Add(entry.Service);
        }
        return result;
    }

    /// <summary>惰性释放 30 分钟无请求的过期令牌映射（I2，复用惰性检查模式）。</summary>
    private void ReleaseExpiredTokens()
    {
        var now = Clock();
        lock (_tokenLock)
        {
            foreach (var (token, entry) in _tokenToService)
            {
                if ((now - entry.LastUsedAt).TotalMinutes >= TokenTtlMinutes)
                {
                    _tokenToService.TryRemove(token, out _);
                    _serviceToToken.TryRemove(entry.ServiceId, out _);
                }
            }
        }
    }

    private void LoadFile(string filePath)
        => LoadFileInto(filePath, _services);

    /// <summary>解析单个服务文件并构建服务写入指定字典（供 LoadFromDirectory / ReloadFromDirectory 共用）。</summary>
    private void LoadFileInto(string filePath, IDictionary<string, ServiceEntry> target)
    {
        var json = File.ReadAllText(filePath);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var serviceId = root.GetProperty("serviceId").GetString()!;
        var provider = root.GetProperty("provider").GetString()!;
        var quality = root.GetProperty("quality").GetDouble();
        var cost = root.GetProperty("cost").GetDouble();
        var cachePreferring = root.TryGetProperty("cachePreferring", out var cp)
            && cp.ValueKind == JsonValueKind.True;
        var apiKey = root.GetProperty("apiKey").GetString()!;

        if (string.IsNullOrEmpty(serviceId))
            throw new InvalidOperationException("serviceId 不能为空");
        if (string.IsNullOrEmpty(provider))
            throw new InvalidOperationException("provider 不能为空");
        if (string.IsNullOrEmpty(apiKey))
            throw new InvalidOperationException("apiKey 不能为空");

        if (!_providerClientTypes.TryGetValue(provider, out var clientType))
            throw new InvalidOperationException($"未找到 provider '{provider}' 的 client 实现类");

        var client = (IAiServiceClient)Activator.CreateInstance(clientType)!;
        client.Initialize(root.Clone(), apiKey);

        var service = new AiService(serviceId, client, quality, cost, cachePreferring);
        if (target.TryGetValue(serviceId, out var existing))
            throw new DuplicateAiServiceIdException(
                $"AI 服务 serviceId 重复：'{serviceId}'（{existing.SourceFilePath ?? "(手动注册)"} 与 {filePath}）");
        target[serviceId] = new ServiceEntry(service, AiServiceState.Available, Interlocked.Increment(ref _nextOrder), filePath);
    }

    /// <summary>反射扫描已加载程序集中所有标注 [AiServiceProvider] 的 IAiServiceClient 实现类。</summary>
    private static Dictionary<string, Type> ScanProviderClientTypes()
    {
        var result = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch { continue; }

            foreach (var type in types)
            {
                if (type.IsAbstract || type.IsInterface)
                    continue;
                if (!typeof(IAiServiceClient).IsAssignableFrom(type))
                    continue;

                var attr = type.GetCustomAttribute<AiServiceProviderAttribute>();
                if (attr == null)
                    continue;

                var hasParameterlessCtor = type.GetConstructors()
                    .Any(c => c.GetParameters().Length == 0);
                if (!hasParameterlessCtor)
                    continue;

                result[attr.ProviderName] = type;
            }
        }
        return result;
    }

    private class ServiceEntry
    {
        public AiService Service { get; }
        public AiServiceState State;
        public DateTimeOffset? CooldownUntil;
        public int Order;
        public string? SourceFilePath;
        public ServiceEntry(AiService service, AiServiceState state, int order, string? sourceFilePath)
        {
            Service = service;
            State = state;
            Order = order;
            SourceFilePath = sourceFilePath;
        }
    }

    /// <summary>令牌映射条目。</summary>
    private sealed record TokenEntry(
        string ServiceId,
        DateTimeOffset LastUsedAt,
        bool IsExclusive);
}
