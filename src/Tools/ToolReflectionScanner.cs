using System.Reflection;

namespace Orange.Ams.Tools;

/// <summary>反射扫描器——扫描类型中的 [ToolFunction] 方法并注册。独立工具类，不附着模块。</summary>
public sealed class ToolReflectionScanner
{
    private readonly Action<ToolFunction> _register;
    private readonly Action<ToolMetadata>? _registerMetadata;
    private readonly string? _defaultPackage;

    /// <summary>
    /// 创建扫描器。
    /// </summary>
    /// <param name="register">工具注册回调。</param>
    /// <param name="defaultPackage">默认包名（可选）。类型无类级 [ToolPackage] 特性时使用（测试手动扫描场景）；两者皆无时由 FromMethod 抛异常。</param>
    /// <param name="registerMetadata">元数据注册回调（可选，I3 双回调）。类型有 [ToolPackage] 特性时双产出 ToolFunction + ToolMetadata；无特性仅产出 ToolFunction（不注册元数据）。</param>
    public ToolReflectionScanner(
        Action<ToolFunction> register,
        string? defaultPackage = null,
        Action<ToolMetadata>? registerMetadata = null)
    {
        _register = register ?? throw new ArgumentNullException(nameof(register));
        _defaultPackage = defaultPackage;
        _registerMetadata = registerMetadata;
    }

    /// <summary>扫描类型的所有 [ToolFunction] 方法并注册。</summary>
    public void ScanType(Type type, object? target = null)
    {
        var methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            .Where(m => m.GetCustomAttribute<ToolFunctionAttribute>() != null);

        // 类级 [ToolPackage]：有则双产出（ToolFunction + ToolMetadata）；无则仅 ToolFunction（用 defaultPackage 兜底包名）
        var packageAttr = type.GetCustomAttribute<ToolPackageAttribute>();

        foreach (var method in methods)
        {
            var function = new ToolFunctionFromMethod(method, target, package: packageAttr?.Package ?? _defaultPackage);
            _register(function);

            if (_registerMetadata is not null && packageAttr is not null)
            {
                _registerMetadata(ToolMetadata.From(function, ToolSourceType.Reflection));
            }
        }
    }

    /// <summary>扫描对象实例的所有 [ToolFunction] 方法并注册。</summary>
    public void ScanObject(object obj)
    {
        ScanType(obj.GetType(), obj);
    }

    /// <summary>扫描程序集中所有带 [ToolFunction] 方法的类型并注册。</summary>
    public void ScanAssembly(Assembly assembly)
    {
        var typesWithTools = assembly.GetTypes()
            .Where(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                .Any(m => m.GetCustomAttribute<ToolFunctionAttribute>() != null));

        foreach (var type in typesWithTools)
        {
            // 静态类（IsAbstract && IsSealed）target=null
            object? target = null;
            if (!(type.IsAbstract && type.IsSealed))
            {
                // 决策 85：实例类若无无参构造函数，抛 InvalidOperationException（fail-fast）
                // 优先查找严格无参构造，再查找所有参数均有默认值的构造
                var ctor = type.GetConstructor(Type.EmptyTypes);
                if (ctor != null)
                {
                    target = ctor.Invoke(null);
                }
                else
                {
                    // 查找所有参数均有默认值的构造函数
                    var candidate = type.GetConstructors()
                        .FirstOrDefault(c => c.GetParameters().All(p => p.HasDefaultValue));
                    if (candidate == null)
                        throw new InvalidOperationException(
                            $"类型 '{type.FullName}' 含 [ToolFunction] 方法但无无参构造函数，无法实例化");
                    var args = candidate.GetParameters()
                        .Select(p => p.DefaultValue)
                        .ToArray();
                    target = candidate.Invoke(args);
                }
            }
            ScanType(type, target);
        }
    }
}
