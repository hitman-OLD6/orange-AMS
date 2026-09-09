using System.Reflection;

namespace Orange.Ams.Tools;

/// <summary>
/// 动态工具程序集反射辅助（Script/Assembly loader 共享）——从编译/加载的程序集中
/// 按 [ToolFunction] 方法定位单个 tool（I1-c/Q13-a：一个 tool 一个元数据，元数据为准）。
/// </summary>
public static class ToolReflectionHelper
{
    /// <summary>
    /// 从程序集定位并构建 ToolFunction：扫描全部 [ToolFunction] 方法，按 toolId 匹配（须恰一个），
    /// 构建 ToolFunctionFromMethod（显式传 package/toolId/description，强制与元数据一致，覆盖反射默认解析）。
    /// </summary>
    /// <exception cref="ToolLoadException">无匹配 / 多个匹配 / 实例类型无法构造。</exception>
    public static ToolFunction CreateToolFromAssembly(Assembly assembly, ToolMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(metadata);

        var matches = new List<(MethodInfo Method, object? Target, string ToolId, string Description)>();
        foreach (var type in assembly.GetTypes())
        {
            // 仅处理含 [ToolFunction] 方法的类型（跳过编译器生成的匿名类型等无关类型）
            var toolMethods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                .Where(m => m.GetCustomAttribute<ToolFunctionAttribute>() != null)
                .ToList();
            if (toolMethods.Count == 0)
                continue;

            object? target;
            try
            {
                target = ResolveTarget(type);
            }
            catch (ToolLoadException)
            {
                // 实例构造失败（无无参构造函数）——跳过该类型，不因无关类型阻塞整体
                continue;
            }
            foreach (var method in toolMethods)
            {
                var attr = method.GetCustomAttribute<ToolFunctionAttribute>()!;
                var toolId = ResolveToolId(method, attr);
                if (toolId == metadata.ToolId)
                    matches.Add((method, target, toolId, attr.Description));
            }
        }

        if (matches.Count == 0)
            throw new ToolLoadException($"工具 '{metadata.FullName}'：程序集中未找到 toolId='{metadata.ToolId}' 的 [ToolFunction] 方法");
        if (matches.Count > 1)
            throw new ToolLoadException($"工具 '{metadata.FullName}'：程序集中匹配到 {matches.Count} 个 toolId='{metadata.ToolId}' 的 [ToolFunction] 方法（期望恰 1 个，一个 .csx = 一个 tool）");

        var (matchMethod, matchTarget, _, _) = matches[0];
        return new ToolFunctionFromMethod(
            matchMethod,
            matchTarget,
            package: metadata.Package,
            nameOverride: metadata.ToolId,
            descriptionOverride: metadata.Description);
    }

    /// <summary>获取程序集中全部 [ToolFunction] 方法的 (toolId, description) 列表（CreateTool 一致性校验用）。</summary>
    public static IReadOnlyList<(string ToolId, string Description)> GetToolIds(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var result = new List<(string, string)>();
        foreach (var type in assembly.GetTypes())
        {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                if (method.GetCustomAttribute<ToolFunctionAttribute>() is not { } attr)
                    continue;
                result.Add((ResolveToolId(method, attr), attr.Description));
            }
        }
        return result;
    }

    /// <summary>解析 toolId：特性 Name &gt; 方法名去 Async 后缀（与 ToolFunctionFromMethod.ResolveName 一致）。</summary>
    private static string ResolveToolId(MethodInfo method, ToolFunctionAttribute attr)
    {
        if (attr.Name is not null)
            return attr.Name;
        var methodName = method.Name;
        return methodName.EndsWith("Async") ? methodName[..^5] : methodName;
    }

    /// <summary>实例化工具类型：静态类 target=null；实例类需无参构造（或全默认值参数构造），否则抛 ToolLoadException。</summary>
    private static object? ResolveTarget(Type type)
    {
        if (type.IsAbstract && type.IsSealed)
            return null; // 静态类

        var ctor = type.GetConstructor(Type.EmptyTypes);
        if (ctor is not null)
            return ctor.Invoke(null);

        var candidate = type.GetConstructors()
            .FirstOrDefault(c => c.GetParameters().All(p => p.HasDefaultValue));
        if (candidate is null)
            throw new ToolLoadException($"类型 '{type.FullName}' 含 [ToolFunction] 方法但无无参构造函数，无法实例化");
        var args = candidate.GetParameters().Select(p => p.DefaultValue).ToArray();
        return candidate.Invoke(args);
    }
}
