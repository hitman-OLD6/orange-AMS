namespace Orange.Ams.AiService;

using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

/// <summary>
/// AI 服务管理器--框架内管理所有已注册 AI 服务的容器与调度入口。
/// 持有 AI 服务注册表 + per-(role,agent) 缓存映射表，提供 AI 服务的注册、查询与内部托管分配。
/// 框架级对象，非模块。构造函数仅做轻量工作（扫描 provider 类型）。
/// </summary>
public sealed class AiServiceManager
{
    private readonly Dictionary<string, Type> _providerClientTypes;
    private readonly ConcurrentDictionary<string, ServiceEntry> _services = new();

    // 缓存映射表
    // 1. per-(role,agent) -> last-service：用于全匹配加分（同 role+agent 复用缓存）
    // 2. per-service -> last-used (role,agent)：用于冲突扣分（不同 role 用此服务会覆盖别人的缓存）
    private readonly ConcurrentDictionary<string, RoleAgentServiceRecord> _roleAgentLastService = new();
    private readonly ConcurrentDictionary<string, ServiceUsageRecord> _serviceLastUsed = new();
    private readonly object _cacheLock = new();

    // 缓存命中率计算常量
    private const double FullMatchBase = 100.0;
    private const double RoleMatchBase = 50.0;
    private const double ConflictPenaltyBase = -100.0;
    private const double DecayWindowMinutes = 20.0;
    private const double VolumeFullBaseline = 1000.0;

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

    /// <summary>从目录加载 AI 服务配置（json 文件）。目录不存在或为空时自动生成占位配置文件供用户参考。</summary>
    public void LoadFromDirectory(string workspaceRoot)
    {
        var dir = Path.Combine(workspaceRoot, "ai-services");
        if (!Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
            GeneratePlaceholderConfigs(dir);
        }
        else if (Directory.GetFiles(dir, "*.json").Length == 0)
        {
            GeneratePlaceholderConfigs(dir);
        }

        foreach (var file in Directory.GetFiles(dir, "*.json"))
        {
            try { LoadFile(file); }
            catch (Exception ex)
            {
                Console.WriteLine($"[警告] 跳过 AI 服务配置 {file}: {ex.Message}");
            }
        }

        if (_services.IsEmpty)
            throw new AiServicesNotConfiguredException(
                "无有效 AI 服务，启动失败：请在 ai-services 目录配置 AI 服务（参考自动生成的 *.example.json）");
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
    public void Register(string serviceId, IAiServiceClient client, double quality, double cost)
    {
        var service = new AiService(serviceId, client, quality, cost);
        _services[serviceId] = new ServiceEntry(service, AiServiceState.Available);
    }

    /// <summary>获取可用服务列表（自动检查冷却恢复）。</summary>
    internal List<AiService> GetAvailableServices()
    {
        var now = DateTimeOffset.UtcNow;
        var available = new List<AiService>();
        foreach (var (id, entry) in _services)
        {
            if (entry.State == AiServiceState.CoolingDown &&
                entry.CooldownUntil.HasValue && now >= entry.CooldownUntil.Value)
            {
                entry.State = AiServiceState.Available;
                entry.CooldownUntil = null;
            }
            if (entry.State == AiServiceState.Available)
                available.Add(entry.Service);
        }
        return available;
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
    /// 内部托管分配：从可用服务池中选取最优服务。
    /// 流程：
    /// 1. 对每个可用服务计算缓存命中率（per-(role,agent) 映射，全匹配 +100，否则 0）
    /// 2. 从 RoleDefinitionRegistry 取 Role 的 ServiceScoringLambda 打分
    /// 3. 动态 jitter：
    ///    - 无缓存匹配（cacheScore==0）：jitter = spread * 0.8，使相邻层级有 ~17% 探索概率
    ///    - 有缓存匹配（cacheScore>0）：jitter = 5，仅打散同层级同分服务
    /// 4. 过滤负值，选最高分
    /// </summary>
    internal AiService? SelectService(string roleId, string agentId, int textVolume,
        IReadOnlySet<Type>? requiredModalities = null)
    {
        var available = GetAvailableServices();
        if (available.Count == 0)
            return null;

        // 模态过滤
        if (requiredModalities is { Count: > 0 })
        {
            available = available
                .Where(s => requiredModalities.IsSubsetOf(s.ModalityCapabilities))
                .ToList();
            if (available.Count == 0)
                return null;
        }

        var roleDef = RoleDefinitionRegistry.Get(roleId);
        var scoringLambda = roleDef?.ResolveScoringLambda()
            ?? ((price, quality, cacheHitRate) => quality * 20 - price * 15 + cacheHitRate * 3.0);

        // 第一遍：计算每个服务的基础分和缓存加分
        var entries = new List<(AiService Service, double BaseScore, double CacheScore)>();
        foreach (var service in available)
        {
            var info = service.ToInfo();
            var cacheHitRate = ComputeCacheHitRate(service.ServiceId, roleId, agentId, textVolume);
            var baseScore = scoringLambda(info.Cost, info.Quality, 0);
            var fullScore = scoringLambda(info.Cost, info.Quality, cacheHitRate);
            var cacheScore = fullScore - baseScore;
            entries.Add((service, baseScore, cacheScore));
        }

        // 动态 jitter range：基于所有可用服务的基础分 spread
        var maxBase = entries.Max(x => x.BaseScore);
        var minBase = entries.Min(x => x.BaseScore);
        var spread = maxBase - minBase;
        var exploreJitter = Math.Max(spread * 0.8, 20.0);

        // 第二遍：打分 + 动态 jitter
        var scored = new List<(AiService Service, double Score)>();
        foreach (var (service, baseScore, cacheScore) in entries)
        {
            var score = baseScore + cacheScore;

            // 无缓存匹配 -> 大 jitter 探索所有层级
            // 有缓存匹配 -> 小 jitter 仅打散同层级同分
            var jitter = cacheScore > 0
                ? Random.Shared.NextDouble() * 5.0
                : Random.Shared.NextDouble() * exploreJitter;
            score += jitter;

            if (score >= 0)
                scored.Add((service, score));
        }

        if (scored.Count == 0)
            return null;

        return scored.OrderByDescending(x => x.Score).First().Service;
    }

    /// <summary>
    /// 请求成功后更新缓存映射表。
    /// 同时更新 per-(role,agent) 和 per-service 两个映射。
    /// </summary>
    internal void UpdateCacheMapping(string serviceId, string roleId, string agentId, int textVolume)
    {
        var key = $"{roleId}:{agentId}";
        var now = DateTimeOffset.UtcNow;
        lock (_cacheLock)
        {
            _roleAgentLastService[key] = new RoleAgentServiceRecord(serviceId, now, textVolume);
            _serviceLastUsed[serviceId] = new ServiceUsageRecord(roleId, agentId, now, textVolume);
        }
    }

    /// <summary>
    /// 计算指定服务对当前 (roleId, agentId) 请求的缓存命中率评分（-100~100）。
    /// 同时查两个映射：
    /// 1. per-(role,agent) 映射：此 role+agent 之前用的服务是否 == 当前服务
    ///    -> 是：全匹配 +100 * tf * vf（复用缓存）
    /// 2. per-service 映射：此服务最后被谁用了
    ///    -> 全匹配已处理（步骤1）
    ///    -> role 匹配 agent 不匹配：部分命中 +50 * tf * vf
    ///    -> agent 匹配 role 不匹配：0（例外）
    ///    -> 都不匹配：缓存冲突 -100 * tf * vf（用此服务会覆盖别人的缓存）
    ///    -> 服务无记录：0
    /// </summary>
    private double ComputeCacheHitRate(string serviceId, string roleId, string agentId, int textVolume)
    {
        var key = $"{roleId}:{agentId}";
        lock (_cacheLock)
        {
            // 步骤1：per-(role,agent) 全匹配检测
            if (_roleAgentLastService.TryGetValue(key, out var raRecord)
                && raRecord.ServiceId == serviceId)
            {
                var timeFactor = ComputeTimeFactor(raRecord.Timestamp);
                return ComputeScore(FullMatchBase, timeFactor, textVolume);
            }

            // 步骤2：per-service 冲突检测
            if (!_serviceLastUsed.TryGetValue(serviceId, out var svcRecord))
                return 0; // 服务从未被使用

            bool roleMatch = svcRecord.RoleId == roleId;
            bool agentMatch = svcRecord.AgentId == agentId;

            if (roleMatch && !agentMatch)
            {
                // Role 匹配 agent 不匹配 -> 部分缓存命中
                var timeFactor = ComputeTimeFactor(svcRecord.Timestamp);
                return ComputeScore(RoleMatchBase, timeFactor, textVolume);
            }

            if (!roleMatch && agentMatch)
                return 0; // agent 匹配 role 不匹配 -> 例外

            if (!roleMatch && !agentMatch)
            {
                // 都不匹配 -> 缓存冲突惩罚：用此服务会覆盖别人的缓存
                var timeFactor = ComputeTimeFactor(svcRecord.Timestamp);
                return ComputeScore(ConflictPenaltyBase, timeFactor, textVolume);
            }

            // roleMatch && agentMatch 但 per-(role,agent) 未指向此服务
            // 不应到达此处（步骤1已处理），安全兜底
            return 0;
        }
    }

    private static double ComputeTimeFactor(DateTimeOffset lastUsed)
    {
        var elapsed = DateTimeOffset.UtcNow - lastUsed;
        var minutes = elapsed.TotalMinutes;
        if (minutes >= DecayWindowMinutes)
            return 0;
        return 1.0 - minutes / DecayWindowMinutes;
    }

    private static double ComputeScore(double baseScore, double timeFactor, int textVolume)
    {
        var volumeFactor = Math.Min(1.0, textVolume / VolumeFullBaseline);
        return baseScore * timeFactor * volumeFactor;
    }

    private void LoadFile(string filePath)
    {
        var json = File.ReadAllText(filePath);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var serviceId = root.GetProperty("serviceId").GetString()!;
        var provider = root.GetProperty("provider").GetString()!;
        var quality = root.GetProperty("quality").GetDouble();
        var cost = root.GetProperty("cost").GetDouble();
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

        Register(serviceId, client, quality, cost);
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
        public ServiceEntry(AiService service, AiServiceState state)
        {
            Service = service;
            State = state;
        }
    }

    /// <summary>per-(role,agent) 最后使用的服务记录。</summary>
    private sealed record RoleAgentServiceRecord(
        string ServiceId,
        DateTimeOffset Timestamp,
        int TextVolume);

    /// <summary>per-service 最后被谁使用的记录（用于冲突检测）。</summary>
    private sealed record ServiceUsageRecord(
        string RoleId,
        string AgentId,
        DateTimeOffset Timestamp,
        int TextVolume);
}
