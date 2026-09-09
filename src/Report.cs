namespace Orange.Ams;

/// <summary>
/// Report 组合体——委托执行结果的语义产物。
/// 委托必须且只能返回一个 Report。reportTypeId 取代原 ReportStatus 枚举。
/// 后端根据执行结果自决汇报类型（从专有汇报+通用汇报中选择）。
/// </summary>
/// <param name="ReportTypeId">汇报类型标识（对应 ReportDefinition.TypeId）。</param>
/// <param name="ReportJson">汇报 JSON 内容。</param>
public record Report(string ReportTypeId, string ReportJson);
