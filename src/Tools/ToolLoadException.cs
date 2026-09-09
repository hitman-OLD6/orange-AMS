namespace Orange.Ams.Tools;

/// <summary>
/// 工具加载失败异常——loader 依据元数据加载失败（编译错误 / 类型不匹配 / toolId 不一致等）时抛出。
/// Message 携带详细错误信息，供 LoadToolPackage 收集并作为失败项 result 原文透传调用 agent（Q13-c，单次最多 5 条）。
/// </summary>
public sealed class ToolLoadException : Exception
{
    public ToolLoadException(string message) : base(message) { }

    public ToolLoadException(string message, Exception innerException) : base(message, innerException) { }
}
