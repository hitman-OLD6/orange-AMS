using System.Collections.Concurrent;
using System.Reflection;

using Orange.Ams.Tools;

namespace Orange.Ams.Assets;

/// <summary>
/// hook 脚本执行器——从委托定义 Hooks 查脚本引用，编译 .csx 并调用约定方法。
/// 编译复用 <see cref="ScriptCompiler"/>；结果缓存（按脚本绝对路径键控，资产重载时 <see cref="ClearCache"/>）；
/// 失败记录警告不阻断主流程。
/// M-3：缓存解析后的 Run 方法 <see cref="MethodInfo"/>（首次编译时 Assembly.Load 一次），
/// 后续 hook 直接 Invoke——避免每次 hook 触发重复 Assembly.Load 造成程序集泄漏/类型冲突。
/// </summary>
public static class ScriptHookRunner
{
    private sealed record CompiledScript(MethodInfo? RunMethod);

    private static readonly ConcurrentDictionary<string, CompiledScript> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>执行指定 hook 点脚本（无引用/编译失败/方法缺失 → 警告返回）。</summary>
    public static void Run(DelegationDefinition def, string hookPoint, ScriptHookContext ctx)
    {
        if (def?.Hooks is not { Count: > 0 })
            return;
        if (!def.Hooks.TryGetValue(hookPoint, out var scriptPath) || string.IsNullOrEmpty(scriptPath))
            return;
        if (ctx is null)
            return;

        try
        {
            var compiled = Cache.GetOrAdd(scriptPath, Compile);
            if (compiled.RunMethod is null)
                return; // 编译失败/无 Run 方法已记录警告

            if (TryInvoke(compiled.RunMethod, hookPoint, ctx))
                return;
            Console.Error.WriteLine($"[ScriptHook] hook '{hookPoint}' 脚本无匹配的约定 Run 方法：{scriptPath}");
        }
        catch (Exception ex)
        {
            // hook 失败不阻断主流程
            Console.Error.WriteLine($"[ScriptHook] hook '{hookPoint}' 执行异常（不阻断）：{ex.Message}");
        }
    }

    /// <summary>清空编译缓存（资产重载时调用）。</summary>
    public static void ClearCache() => Cache.Clear();

    /// <summary>编译脚本（缓存键 = 绝对路径）并解析约定 Run 方法。失败返回 null 方法并记录警告。</summary>
    private static CompiledScript Compile(string scriptPath)
    {
        try
        {
            var source = File.ReadAllText(scriptPath);
            var bytes = ScriptCompiler.CompileToBytes(source, ScriptCompiler.CollectReferences(), out var errors);
            if (bytes is null)
            {
                Console.Error.WriteLine($"[ScriptHook] 脚本编译失败：{scriptPath}\n{ScriptCompiler.FormatDiagnostics(errors)}");
                return new CompiledScript(null);
            }
            var assembly = Assembly.Load(bytes);
            foreach (var type in assembly.GetTypes())
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy))
                {
                    if (method.Name != "Run")
                        continue;
                    return new CompiledScript(method);
                }
            }
            Console.Error.WriteLine($"[ScriptHook] 脚本无约定 Run 方法：{scriptPath}");
            return new CompiledScript(null);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ScriptHook] 脚本读取失败：{scriptPath}：{ex.Message}");
            return new CompiledScript(null);
        }
    }

    /// <summary>按 hook 点签名匹配并调用约定 Run 方法。找到并调用返回 true。</summary>
    private static bool TryInvoke(MethodInfo method, string hookPoint, ScriptHookContext ctx)
    {
        var parameters = method.GetParameters();
        object?[] args;
        switch (hookPoint)
        {
            case "onChildCreated":
            case "onChildReady":
            case "onChildRestored":
                if (!SignatureMatches(parameters, typeof(Agent), typeof(string), typeof(string)))
                    return false;
                args = new object?[] { ctx.Agent, ctx.DelegationTypeId, ctx.DelegationJson ?? "" };
                break;
            case "onDelegationCompleted":
                if (!SignatureMatches(parameters, typeof(Report), typeof(string)) || ctx.Report is null)
                    return false;
                args = new object?[] { ctx.Report, ctx.DelegationTypeId };
                break;
            case "onDelegationAborted":
                if (!SignatureMatches(parameters, typeof(string), typeof(string)))
                    return false;
                args = new object?[] { ctx.DelegationTypeId, ctx.AbortReason ?? "" };
                break;
            default:
                return false;
        }
        try
        {
            method.Invoke(null, args);
            return true;
        }
        catch (Exception ex)
        {
            // N-2：脚本异常不吞没——记录日志（已执行视为已处理，不重复尝试其他方法）
            Console.Error.WriteLine($"[ScriptHook] hook '{hookPoint}' 脚本方法执行异常（不阻断）：{ex.Message}");
            return true;
        }
    }

    private static bool SignatureMatches(ParameterInfo[] parameters, params Type[] types)
    {
        if (parameters.Length != types.Length)
            return false;
        for (var i = 0; i < parameters.Length; i++)
        {
            if (parameters[i].ParameterType != types[i])
                return false;
        }
        return true;
    }
}

/// <summary>hook 调用上下文（约定签名参数）。</summary>
public sealed class ScriptHookContext
{
    /// <summary>子 Agent（onChild*）或所属 Agent。</summary>
    public required Agent Agent { get; init; }

    /// <summary>委托类型 ID。</summary>
    public required string DelegationTypeId { get; init; }

    /// <summary>委托原始 JSON。</summary>
    public string? DelegationJson { get; init; }

    /// <summary>汇报（onDelegationCompleted）。</summary>
    public Report? Report { get; init; }

    /// <summary>中止原因（onDelegationAborted）。</summary>
    public string? AbortReason { get; init; }
}
