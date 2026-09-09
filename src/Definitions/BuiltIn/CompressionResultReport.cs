using System.ComponentModel;

namespace Orange.Ams;

/// <summary>
/// 压缩结果汇报--上下文压缩完成结果汇报类型。
/// 字段沿用旧 ReportSchema，术语适配：createdMaskCount 等改为 Projection 命名。
/// 旧 status 字段由 ReportDefinition TypeId 承担（success/partial 统一走 CompressionResult，failed 走通用 Failure）。
/// </summary>
public static class CompressionResultReport
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "CompressionResult",
        Name = "压缩结果",
        Description = "上下文压缩完成结果",
        FormType = typeof(CompressionResultForm),
    };
}

/// <summary>压缩结果汇报表单。</summary>
public class CompressionResultForm
{
    [Description("本次压缩做了什么")]
    public string Summary { get; set; } = "";
    [Description("新建投影数")]
    public int CreatedProjectionCount { get; set; }
    [Description("更新投影数")]
    public int UpdatedProjectionCount { get; set; }
    [Description("删除投影数")]
    public int DeletedProjectionCount { get; set; }
    [Description("完整保留的关键信息摘要")]
    public List<string>? PreservedCriticalInfo { get; set; }
    [Description("可能的信息损失或无法压缩项")]
    public List<string>? Warnings { get; set; }
}
