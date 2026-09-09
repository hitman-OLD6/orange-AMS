using System.Reflection;
using System.Text.Json;

namespace Orange.Ams.Tools;

/// <summary>从 MethodInfo 反射创建的工具函数。</summary>
public sealed class ToolFunctionFromMethod : ToolFunction
{
    private readonly MethodInfo _method;
    private readonly object? _target;
    private readonly Func<ToolCallContext, CancellationToken, object?[]> _argumentBinder;

    /// <summary>
    /// 从 MethodInfo 创建工具函数。
    /// </summary>
    /// <param name="method">目标方法。</param>
    /// <param name="target">实例目标（静态方法为 null）。</param>
    /// <param name="package">包名覆盖（可选）。缺省时从 method.DeclaringType 的类级 [ToolPackage] 特性读取；两者皆无时抛异常。</param>
    public ToolFunctionFromMethod(
        MethodInfo method,
        object? target = null,
        string? package = null,
        string? nameOverride = null,
        string? descriptionOverride = null)
        : this(method, target,
            package: ResolvePackage(method, package),
            toolId: ResolveName(method, nameOverride),
            description: ResolveDescription(method, descriptionOverride),
            parameters: ExtractParameters(method),
            timeout: ResolveTimeout(method),
            restoreStrategy: ResolveRestoreStrategy(method),
            useDelegationTimeout: ResolveUseDelegationTimeout(method),
            historyRetentionCount: ResolveHistoryRetentionCount(method))
    {
    }

    /// <summary>private 构造函数（接收 parameters，跳过 ExtractParameters，供 WithParameters 使用）。</summary>
    private ToolFunctionFromMethod(
        MethodInfo method,
        object? target,
        string package,
        string toolId,
        string description,
        IReadOnlyList<ToolParameter> parameters,
        TimeSpan? timeout,
        RestoreStrategy restoreStrategy,
        bool useDelegationTimeout,
        int historyRetentionCount)
        : base(package, toolId, description, parameters, method.ReturnType, timeout, restoreStrategy, useDelegationTimeout, historyRetentionCount)
    {
        _method = method;
        _target = target;
        _argumentBinder = BuildArgumentBinder(method);
    }

    public override ToolFunction WithParameters(ToolParameter[] parameters)
    {
        return new ToolFunctionFromMethod(_method, _target, Package, ToolId, Description, parameters, Timeout, RestoreStrategy, UseDelegationTimeout, HistoryRetentionCount);
    }

    /// <summary>
    /// 解析包名：显式 package &gt; method.DeclaringType 的类级 [ToolPackage] 特性；两者皆无抛异常（所有工具必须声明包）。
    /// </summary>
    public static string ResolvePackage(MethodInfo method, string? packageOverride)
    {
        if (!string.IsNullOrWhiteSpace(packageOverride))
            return packageOverride;

        var declaringType = method.DeclaringType;
        var packageAttr = declaringType?.GetCustomAttribute<ToolPackageAttribute>();
        if (packageAttr is not null)
            return packageAttr.Package;

        throw new InvalidOperationException(
            $"方法 '{method.Name}'（类型 '{declaringType?.FullName}'）未声明所属包：请为类型添加 [ToolPackage(\"包名\")] 或显式传入 package 参数");
    }

    public override async Task<ToolResult> InvokeAsync(ToolCallContext context, CancellationToken cancellationToken)
    {
        var args = _argumentBinder(context, cancellationToken);
        var result = _method.Invoke(_target, args);

        // 处理异步返回（Task / ValueTask），解包为最终值
        object? resolvedValue;
        if (result is Task task)
        {
            await task;
            var resultProperty = task.GetType().GetProperty("Result");
            resolvedValue = resultProperty?.GetValue(task);
        }
        else if (result != null && result.GetType().IsGenericType &&
                 result.GetType().GetGenericTypeDefinition() == typeof(ValueTask<>))
        {
            // 决策 77：用 typeof(ValueTask<>) 精确匹配
            var asTaskMethod = result.GetType().GetMethod("AsTask");
            var taskObj = asTaskMethod?.Invoke(result, null) as Task;
            if (taskObj != null)
            {
                await taskObj;
                var resultProperty = taskObj.GetType().GetProperty("Result");
                resolvedValue = resultProperty?.GetValue(taskObj);
            }
            else
            {
                resolvedValue = null;
            }
        }
        else
        {
            resolvedValue = result;
        }

        // G3：工具方法返回 ToolResult 时直接返回（保留 Status/ErrorMessage）
        if (resolvedValue is ToolResult toolResult)
            return toolResult;

        return ToolResult.Success(context.ToolCallId, SerializeResult(resolvedValue));
    }

    /// <summary>解析函数名：特性 Name > 方法名去 Async 后缀。</summary>
    private static string ResolveName(MethodInfo method, string? nameOverride)
    {
        if (nameOverride != null)
            return nameOverride;

        var attr = method.GetCustomAttribute<ToolFunctionAttribute>();
        if (attr?.Name != null)
            return attr.Name;

        var methodName = method.Name;
        if (methodName.EndsWith("Async"))
            methodName = methodName[..^5];
        return methodName;
    }

    /// <summary>解析描述：参数 > 特性。</summary>
    private static string ResolveDescription(MethodInfo method, string? descriptionOverride)
    {
        if (descriptionOverride != null)
            return descriptionOverride;

        var attr = method.GetCustomAttribute<ToolFunctionAttribute>();
        return attr?.Description ?? string.Empty;
    }

    /// <summary>解析超时：从特性 TimeoutSeconds 属性提取并转为 TimeSpan（ADR 0024，0 = 默认）。</summary>
    private static TimeSpan? ResolveTimeout(MethodInfo method)
    {
        var attr = method.GetCustomAttribute<ToolFunctionAttribute>();
        if (attr is null || attr.TimeoutSeconds <= 0)
            return null;
        return TimeSpan.FromSeconds(attr.TimeoutSeconds);
    }

    /// <summary>解析读档恢复策略：从特性 RestoreStrategy 属性提取（ADR 0027，默认 Normal）。</summary>
    private static RestoreStrategy ResolveRestoreStrategy(MethodInfo method)
    {
        var attr = method.GetCustomAttribute<ToolFunctionAttribute>();
        return attr?.RestoreStrategy ?? RestoreStrategy.Normal;
    }

    /// <summary>解析是否使用委托默认超时：从特性 UseDelegationTimeout 属性提取（默认 false）。</summary>
    private static bool ResolveUseDelegationTimeout(MethodInfo method)
    {
        var attr = method.GetCustomAttribute<ToolFunctionAttribute>();
        return attr?.UseDelegationTimeout ?? false;
    }

    /// <summary>解析历史调用记录保留个数：从特性 HistoryRetentionCount 属性提取（默认 0=不限制）。</summary>
    private static int ResolveHistoryRetentionCount(MethodInfo method)
    {
        var attr = method.GetCustomAttribute<ToolFunctionAttribute>();
        return attr?.HistoryRetentionCount ?? 0;
    }

    /// <summary>从方法参数提取 ToolParameter 列表。</summary>
    private static IReadOnlyList<ToolParameter> ExtractParameters(MethodInfo method)
    {
        var parameters = new List<ToolParameter>();
        foreach (var param in method.GetParameters())
        {
            // 跳过特殊类型（CancellationToken / ToolCallContext，不进入 schema）
            if (param.ParameterType == typeof(CancellationToken))
                continue;
            if (param.ParameterType == typeof(ToolCallContext))
                continue;

            var attr = param.GetCustomAttribute<ToolParameterAttribute>();
            var description = attr?.Description ?? string.Empty;
            var isRequired = !param.HasDefaultValue;

            parameters.Add(new ToolParameter(
                param.Name!,
                description,
                param.ParameterType,
                isRequired));
        }
        return parameters;
    }

    /// <summary>构建参数绑定器：从 ToolCallContext.Arguments 提取参数值。</summary>
    private static Func<ToolCallContext, CancellationToken, object?[]> BuildArgumentBinder(MethodInfo method)
    {
        var methodParams = method.GetParameters();
        return (context, cancellationToken) =>
        {
            var args = new object?[methodParams.Length];
            for (int i = 0; i < methodParams.Length; i++)
            {
                var param = methodParams[i];

                if (param.ParameterType == typeof(CancellationToken))
                {
                    args[i] = cancellationToken;
                    continue;
                }

                if (param.ParameterType == typeof(ToolCallContext))
                {
                    args[i] = context;
                    continue;
                }

                if (context.Arguments.TryGetValue(param.Name!, out var value))
                {
                    args[i] = ConvertValue(value, param.ParameterType);
                }
                else if (param.HasDefaultValue)
                {
                    args[i] = param.DefaultValue;
                }
                else
                {
                    args[i] = param.ParameterType.IsValueType ? Activator.CreateInstance(param.ParameterType) : null;
                }
            }
            return args;
        };
    }

    /// <summary>类型转换（JSON 反序列化的值 -> 目标类型）。</summary>
    private static object? ConvertValue(object? value, Type targetType)
    {
        if (value == null)
            return null;

        var underlying = Nullable.GetUnderlyingType(targetType);
        targetType = underlying ?? targetType;

        if (targetType.IsAssignableFrom(value.GetType()))
            return value;

        // JsonElement -> 目标类型
        if (value is JsonElement jsonElem)
        {
            return JsonSerializer.Deserialize(jsonElem.GetRawText(), targetType);
        }

        // 字符串 -> 目标类型
        if (value is string str)
        {
            if (targetType == typeof(int))
                return Convert.ToInt32(str);
            if (targetType == typeof(long))
                return Convert.ToInt64(str);
            if (targetType == typeof(double) || targetType == typeof(float) || targetType == typeof(decimal))
                return Convert.ToDouble(str);
            if (targetType == typeof(bool))
                return Convert.ToBoolean(str);
            if (targetType.IsEnum)
                return Enum.Parse(targetType, str, ignoreCase: true);
            return JsonSerializer.Deserialize(str, targetType);
        }

        return Convert.ChangeType(value, targetType);
    }

    /// <summary>序列化结果为 JSON（不转义非 ASCII：中文原文透传 agent 可读，I3-a）。</summary>
    private static string SerializeResult(object? result)
    {
        if (result == null)
            return "null";
        if (result is string str)
            return JsonSerializer.Serialize(str, ToolResult.ResultJsonOptions);
        return JsonSerializer.Serialize(result, result.GetType(), ToolResult.ResultJsonOptions);
    }
}
