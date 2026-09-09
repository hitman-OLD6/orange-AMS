using System.Collections.Concurrent;
using System.Reflection;

namespace Orange.Ams;

/// <summary>
/// 模态接口名字符串 → Type 映射工具。
/// 解析顺序：已注册注册表 → Type.GetType（全名）→ 全程序集回退搜索（简单名）。
/// 框架初始化（BuiltInDefinitions.RegisterAll）时注册已知模态接口 IVisionCapable/IAudioCapable。
/// </summary>
public static class ModalityTypeResolver
{
    // m-6：并发读写安全（角色/模态校验可能多线程访问）
    private static readonly ConcurrentDictionary<string, Type> s_registered = new(StringComparer.Ordinal);

    /// <summary>注册已知模态接口名 → Type（框架初始化时注册 IVisionCapable/IAudioCapable 等）。</summary>
    public static void Register(string name, Type type)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(type);
        s_registered[name] = type;
    }

    /// <summary>
    /// 按接口全名/简单名解析 Type。顺序：注册表 → Type.GetType（全名）→ 全程序集回退
    /// （先按全名匹配，再按类型简单名 Name 匹配）。失败返回 null。
    /// </summary>
    public static Type? Resolve(string typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
            return null;

        if (s_registered.TryGetValue(typeName, out var registered))
            return registered;

        var type = Type.GetType(typeName);
        if (type is not null)
            return type;

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            type = assembly.GetType(typeName);
            if (type is not null)
                return type;
        }

        // 简单名回退：按类型 Name 匹配（如 "IVisionCapable" → Orange.Ams.IVisionCapable）
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                foreach (var candidate in assembly.GetTypes())
                {
                    if (candidate.Name == typeName)
                        return candidate;
                }
            }
            catch (ReflectionTypeLoadException)
            {
                // 跳过无法完整反射的程序集
            }
        }

        return null;
    }
}
