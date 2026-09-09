using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Orange.Ams;

/// <summary>
/// 汇报定义——框架级纯静态数据（POCO），描述一个汇报类型。
/// TypeId 即分类（无显式分类字段）。框架预置通用汇报（Success/Failure/Impossible/CapabilityGap），
/// 与引擎一起初始化（BuiltInDefinitions.RegisterAll），所有委托类型自动可用。
/// 专有汇报由委托类型专门定义，经 DelegationDefinition.ReportDefinitionIds[] 声明。
/// </summary>
public sealed class ReportDefinition
{
    /// <summary>汇报类型唯一标识（如 "Failure"、"Impossible"、"CapabilityGap"）。</summary>
    public string TypeId { get; set; } = "";

    /// <summary>汇报类型名称。</summary>
    public string Name { get; set; } = "";

    /// <summary>汇报类型描述。</summary>
    public string Description { get; set; } = "";

    /// <summary>
    /// 汇报表单 JSON Schema（版本定义用，内联 JSON 对象）。与 FormType 二选一。
    /// 表单经 <see cref="SchemaNotationRenderer"/> 渲染为中间态描述供 agent 阅读。
    /// </summary>
    public JsonObject? JsonSchema { get; set; }

    /// <summary>
    /// 汇报表单 POCO 类型（引擎内置定义用，[JsonIgnore] 不序列化）。与 JsonSchema 二选一。
    /// 表单经 <see cref="SchemaNotationRenderer"/> 反射渲染为中间态描述供 agent 阅读。
    /// </summary>
    [JsonIgnore]
    public Type? FormType { get; set; }
}
