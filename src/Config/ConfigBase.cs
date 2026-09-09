using System.Text.Json;
using System.Text.Json.Nodes;

using Orange.Ams.Serialization;

namespace Orange.Ams.Config;

/// <summary>
/// 配置类基类——持配置黑板字典 + JSON reader/writer I/O（ADR 0029）。
/// 子类加强类型字段（转发到黑板字典）。一般模块配置可直接用基类实例（黑板字典模式）。
/// 复用框架 <see cref="ArchiveReader"/>/<see cref="ArchiveWriter"/> 作为 I/O 工具。
/// </summary>
public class ConfigBase
{
    /// <summary>配置黑板字典（通用 key-value 存储）。</summary>
    private readonly Dictionary<string, object?> _blackboard = new();

    /// <summary>此配置对应的模块类型标识（构造时传入）。</summary>
    public string ModuleTypeId { get; }

    // ═══════════════════════════════════════════
    //  类型注册表（供 CreateFromJson 静态工厂方法使用）
    // ═══════════════════════════════════════════

    /// <summary>配置类型注册表：ModuleTypeId → 默认工厂。供 CreateFromJson 查找。</summary>
    private static readonly Dictionary<string, Func<ConfigBase>> s_typeRegistry = new();

    /// <summary>
    /// 注册配置类型 + 默认值工厂（供 CreateFromJson / GenerateTemplate 使用）。
    /// 由 app 层 Initialize 时调用注册框架级配置子类。
    /// </summary>
    public static void RegisterType(string moduleTypeId, Func<ConfigBase> defaultFactory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleTypeId);
        ArgumentNullException.ThrowIfNull(defaultFactory);
        s_typeRegistry[moduleTypeId] = defaultFactory;
    }

    /// <summary>获取所有已注册配置类型的 ModuleTypeId（供 GenerateTemplate 遍历）。</summary>
    internal static IReadOnlyCollection<string> GetRegisteredTypeIds()
        => s_typeRegistry.Keys;

    /// <summary>
    /// 静态工厂方法：根据 moduleTypeId 查找已注册的配置类型 → 创建实例 → Deserialize 填充。
    /// 未注册类型回退为基类 ConfigBase（黑板字典模式）。
    /// </summary>
    public static ConfigBase CreateFromJson(string moduleTypeId, JsonObject? data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleTypeId);

        ConfigBase instance;
        if (s_typeRegistry.TryGetValue(moduleTypeId, out var factory))
            instance = factory();
        else
            instance = new ConfigBase(moduleTypeId);

        if (data is not null)
            instance.Deserialize(data);

        return instance;
    }

    // ═══════════════════════════════════════════
    //  构造
    // ═══════════════════════════════════════════

    /// <summary>创建配置实例。</summary>
    /// <param name="moduleTypeId">此配置对应的模块类型标识。</param>
    public ConfigBase(string moduleTypeId)
    {
        ModuleTypeId = moduleTypeId;
    }

    // ═══════════════════════════════════════════
    //  黑板字典访问
    // ═══════════════════════════════════════════

    /// <summary>从黑板字典取值（泛型转换）。键不存在返回 default。</summary>
    public T? Get<T>(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (!_blackboard.TryGetValue(key, out var value) || value is null)
            return default;
        if (value is T t)
            return t;
        // 数值类型兼容转换（JSON 反序列化后 int/double 类型可能不一致）
        try { return (T)Convert.ChangeType(value, typeof(T)); }
        catch { return default; }
    }

    /// <summary>从黑板字典取值（泛型转换）。键不存在返回 defaultValue。</summary>
    public T Get<T>(string key, T defaultValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (!_blackboard.TryGetValue(key, out var value) || value is null)
            return defaultValue;
        if (value is T t)
            return t;
        try { return (T)Convert.ChangeType(value, typeof(T)); }
        catch { return defaultValue; }
    }

    /// <summary>子类强类型属性 setter 调此写入黑板字典。</summary>
    protected void Set(string key, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        _blackboard[key] = value;
    }

    /// <summary>黑板字典是否包含指定键。</summary>
    public bool ContainsKey(string key)
        => _blackboard.ContainsKey(key);

    /// <summary>黑板字典所有键（供合并遍历）。</summary>
    public IReadOnlyDictionary<string, object?> Blackboard => _blackboard;

    // ═══════════════════════════════════════════
    //  JSON I/O（复用 ArchiveReader/ArchiveWriter）
    // ═══════════════════════════════════════════

    /// <summary>
    /// 子类覆写写入强类型字段到 writer。基类默认把黑板字典所有键值写入。
    /// </summary>
    protected virtual void WriteConfig(ArchiveWriter writer)
    {
        foreach (var (key, value) in _blackboard)
        {
            WriteValue(writer, key, value);
        }
    }

    /// <summary>
    /// 子类覆写从 reader 读取强类型字段。基类默认把 reader 所有键读入黑板字典。
    /// </summary>
    protected virtual void ReadConfig(ArchiveReader reader)
    {
        // 基类黑板字典模式：遍历 reader 底层 JsonObject 所有键读入
        foreach (var (key, value) in reader.ReadAllValues())
        {
            _blackboard[key] = ConvertJsonNode(value);
        }
    }

    /// <summary>创建 ArchiveWriter → 调 WriteConfig → 返回 JsonObject。</summary>
    public JsonObject Serialize()
    {
        var writer = new ArchiveWriter();
        WriteConfig(writer);
        return writer.ToJsonObject();
    }

    /// <summary>创建 ArchiveReader → 调 ReadConfig。</summary>
    public void Deserialize(JsonObject data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var reader = new ArchiveReader(data);
        ReadConfig(reader);
    }

    // ═══════════════════════════════════════════
    //  合并辅助
    // ═══════════════════════════════════════════

    /// <summary>
    /// 用另一个配置的非 null 字段覆盖本配置（合并用）。
    /// 遍历 other 的黑板字典，非 null 值覆盖本配置对应键。
    /// </summary>
    internal void MergeFrom(ConfigBase other)
    {
        ArgumentNullException.ThrowIfNull(other);
        foreach (var (key, value) in other._blackboard)
        {
            if (value is not null)
                _blackboard[key] = value;
        }
    }

    // ═══════════════════════════════════════════
    //  私有辅助
    // ═══════════════════════════════════════════

    /// <summary>按值类型写入 writer（ArchiveWriter 无 object 重载，按运行时类型分发）。</summary>
    private static void WriteValue(ArchiveWriter writer, string key, object? value)
    {
        switch (value)
        {
            case null:
                break;
            case string s:
                writer.Write(key, s);
                break;
            case int i:
                writer.Write(key, i);
                break;
            case bool b:
                writer.Write(key, b);
                break;
            case double d:
                writer.Write(key, d);
                break;
            case Guid g:
                writer.Write(key, g);
                break;
            case JsonObject jo:
                writer.Write(key, jo);
                break;
            case JsonArray ja:
                writer.Write(key, ja);
                break;
            default:
                // 其余类型序列化为 JSON 字符串存储
                writer.Write(key, value.ToString());
                break;
        }
    }

    /// <summary>将 JsonNode 转换为 .NET 值类型存入黑板字典。</summary>
    private static object? ConvertJsonNode(JsonNode? node)
    {
        if (node is null)
            return null;
        if (node is not JsonValue value)
            return node.DeepClone(); // JsonObject / JsonArray

        // 按类型尝试转换（JsonValue.TryGetValue 使用 JSON 反序列化语义）
        if (value.TryGetValue(out string? s))
        {
            if (Guid.TryParse(s, out var g)) return g;
            return s;
        }
        if (value.TryGetValue(out bool b)) return b;
        if (value.TryGetValue(out int i)) return i;
        if (value.TryGetValue(out long l)) return l;
        if (value.TryGetValue(out double d)) return d;
        if (value.TryGetValue(out decimal dec)) return (double)dec;
        return value.ToJsonString();
    }
}
