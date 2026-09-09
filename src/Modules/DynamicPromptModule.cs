using System.Reflection;

using Orange.Ams.Serialization;
using Orange.Ams.Tools;

namespace Orange.Ams;

/// <summary>
/// 动态提示词模块——sealed 上下文贡献者（单脚本，严格一模块对一脚本）。
/// 内部持有一个 .csx 脚本（<see cref="ScriptPath"/>），build 时（[ContextContributor(200)]，
/// record/片段注入层）调用脚本内的约定 Build 方法获取上下文操作，模块自身负责链式调用与合并。
/// 脚本 Build 方法约定：静态方法 <c>Build(Agent)</c>，可返回 <see cref="ContextOperationContainer"/>
/// （遍历 Operations 合并）或 <see cref="IEnumerable{T}"/>（<see cref="ContextOperation"/>，逐个 Add）。
/// 加载方式：委托定义资产 <c>dynamicPromptScript</c> 字段声明脚本路径（AssetManager 解析为绝对路径），
/// 子 agent 初始化 hook（Hooks.onChildCreated）脚本创建本模块实例并注册到 ContextManagerModule。
/// 编译策略（Q9/I6）：首次 Build 惰性编译 + 缓存 MethodInfo；编译失败置 <see cref="_compileFailed"/>
/// 标记（后续跳过不重试）；Build 执行异常记录警告不阻断上下文构建。缓存为模块实例级（单脚本，路径固定）。
/// 归档：持久化脚本绝对路径（WriteArchive/ReadArchive），读档后惰性编译（无需立即重编译）。
/// </summary>
[ContextContributor(200)]
public sealed class DynamicPromptModule : ModuleBase, IContextContributor
{
    private readonly Lock _lock = new();

    /// <summary>已解析的脚本 Build 方法（首次 Build 惰性编译缓存）。</summary>
    private MethodInfo? _buildMethod;

    /// <summary>编译失败标记——置位后后续 Build 直接跳过，不重试编译。</summary>
    private bool _compileFailed;

    /// <summary>动态提示词脚本绝对路径（可为空，空则模块不贡献）。读档时由 ReadArchive 恢复。</summary>
    public string? ScriptPath { get; set; }

    /// <inheritdoc />
    public ContextOperationContainer Build(ContextOperationContainer operations, BuildContext context)
    {
        ArgumentNullException.ThrowIfNull(operations);
        if (Owner is null || string.IsNullOrEmpty(ScriptPath))
            return operations;

        var method = GetBuildMethod();
        if (method is null)
            return operations;

        try
        {
            var result = method.Invoke(null, [Owner]);
            switch (result)
            {
                case ContextOperationContainer container:
                    foreach (var op in container.Operations)
                        operations.Add(op);
                    break;
                case IEnumerable<ContextOperation> list:
                    foreach (var op in list)
                        operations.Add(op);
                    break;
                default:
                    Console.Error.WriteLine(
                        $"[DynamicPrompt] 脚本 Build 返回类型不受支持（{result?.GetType().Name ?? "null"}）：{ScriptPath}");
                    break;
            }
        }
        catch (Exception ex)
        {
            // I6-a：脚本执行异常不阻断上下文构建
            Console.Error.WriteLine($"[DynamicPrompt] 脚本 Build 执行异常（不阻断）：{ex.Message}");
        }
        return operations;
    }

    // ===== 归档/读档（持久化脚本绝对路径，读档后惰性编译）=====

    /// <inheritdoc />
    protected override void WriteArchive(ArchiveWriter writer)
    {
        if (!string.IsNullOrEmpty(ScriptPath))
            writer.Write("scriptPath", ScriptPath);
    }

    /// <inheritdoc />
    protected override void ReadArchive(ArchiveReader reader)
    {
        ScriptPath = reader.ReadNullableString("scriptPath");
    }

    /// <summary>获取脚本约定 Build 方法（惰性编译 + 缓存）。失败返回 null 并记录警告（编译失败置标记）。</summary>
    private MethodInfo? GetBuildMethod()
    {
        if (_buildMethod is not null || _compileFailed)
            return _buildMethod;
        lock (_lock)
        {
            if (_buildMethod is not null || _compileFailed)
                return _buildMethod;
            try
            {
                var source = File.ReadAllText(ScriptPath!);
                var bytes = ScriptCompiler.CompileToBytes(source, ScriptCompiler.CollectReferences(), out var errors);
                if (bytes is null)
                {
                    _compileFailed = true;
                    Console.Error.WriteLine(
                        $"[DynamicPrompt] 脚本编译失败：{ScriptPath}\n{ScriptCompiler.FormatDiagnostics(errors)}");
                    return null;
                }
                var assembly = Assembly.Load(bytes);
                foreach (var type in assembly.GetTypes())
                {
                    foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy))
                    {
                        if (!IsBuildMethod(method))
                            continue;
                        _buildMethod = method;
                        return method;
                    }
                }
                _compileFailed = true;
                Console.Error.WriteLine($"[DynamicPrompt] 脚本无约定 Build 方法：{ScriptPath}");
                return null;
            }
            catch (Exception ex)
            {
                _compileFailed = true;
                Console.Error.WriteLine($"[DynamicPrompt] 脚本读取/编译失败：{ScriptPath}：{ex.Message}");
                return null;
            }
        }
    }

    /// <summary>校验方法为约定 Build 签名：静态、名 Build、单参数 Agent、返回 ContextOperationContainer 或 IEnumerable&lt;ContextOperation&gt;。</summary>
    private static bool IsBuildMethod(MethodInfo method)
    {
        if (method.Name != "Build")
            return false;
        var parameters = method.GetParameters();
        if (parameters.Length != 1 || parameters[0].ParameterType != typeof(Agent))
            return false;
        var returnType = method.ReturnType;
        return returnType == typeof(ContextOperationContainer)
            || typeof(IEnumerable<ContextOperation>).IsAssignableFrom(returnType);
    }
}
