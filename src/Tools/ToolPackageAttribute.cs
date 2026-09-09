namespace Orange.Ams.Tools;

/// <summary>
/// 工具包声明（类级特性）——标记静态工具类所属的工具包。
/// 仅声明包名（I3=b：标签放包元数据，不在特性中）。
/// 反射扫描时由 ToolReflectionScanner 读取，作为该类内全部 [ToolFunction] 方法的包名来源。
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class ToolPackageAttribute : Attribute
{
    /// <summary>包名（禁止包含 '.'，全名 = 包名.toolID）。</summary>
    public string Package { get; }

    public ToolPackageAttribute(string package)
    {
        if (string.IsNullOrWhiteSpace(package))
            throw new ArgumentException("包名不能为空", nameof(package));
        Package = package;
    }
}
