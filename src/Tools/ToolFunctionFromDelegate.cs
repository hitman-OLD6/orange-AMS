using System.Text.Json;

namespace Orange.Ams.Tools;

/// <summary>从 CSDelegate 创建的工具函数。</summary>
public sealed class ToolFunctionFromDelegate : ToolFunction
{
    private readonly Func<ToolCallContext, CancellationToken, Task<ToolResult>> _implementation;

    /// <summary>
    /// 从 CSDelegate 创建工具函数。
    /// </summary>
    /// <param name="package">所属包名（全名 = 包名_toolId，下划线分隔）。</param>
    /// <param name="toolId">工具 ID（包内标识）。</param>
    public ToolFunctionFromDelegate(
        string package,
        string toolId,
        string description,
        IReadOnlyList<ToolParameter> parameters,
        Type returnType,
        Func<ToolCallContext, CancellationToken, Task<ToolResult>> implementation,
        TimeSpan? timeout = null,
        RestoreStrategy restoreStrategy = RestoreStrategy.Normal,
        bool useDelegationTimeout = false,
        int historyRetentionCount = 0)
        : base(package, toolId, description, parameters, returnType, timeout, restoreStrategy, useDelegationTimeout, historyRetentionCount)
    {
        _implementation = implementation ?? throw new ArgumentNullException(nameof(implementation));
    }

    public override Task<ToolResult> InvokeAsync(ToolCallContext context, CancellationToken cancellationToken)
    {
        return _implementation(context, cancellationToken);
    }

    public override ToolFunction WithParameters(ToolParameter[] parameters)
    {
        return new ToolFunctionFromDelegate(Package, ToolId, Description, parameters, ReturnType, _implementation, Timeout, RestoreStrategy, UseDelegationTimeout, HistoryRetentionCount);
    }
}
