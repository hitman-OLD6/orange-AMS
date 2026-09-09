using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Orange.Ams;

/// <summary>
/// 委托定义——框架级纯静态数据（POCO），描述一个可委托的责任边界。
/// 从 JSON 反序列化或代码构造。Agent 通过委托发现工具间接感知委托类型，不直接看见 Role。
/// Role 选择由委托定义引用的后端定义决定（非直接在委托定义中指定）。
/// </summary>
public sealed class DelegationDefinition
{
    /// <summary>委托类型唯一标识。</summary>
    public string TypeId { get; set; } = "";

    /// <summary>委托类型名称。</summary>
    public string Name { get; set; } = "";

    /// <summary>委托类型描述。</summary>
    public string Description { get; set; } = "";

    /// <summary>委托分类（交付型/操作型）。</summary>
    public DelegationCategory DelegationCategory { get; set; } = DelegationCategory.Delivery;

    /// <summary>
    /// 委托表单 JSON Schema（版本定义用，内联 JSON 对象）。与 FormType 二选一。
    /// 表单经 <see cref="SchemaNotationRenderer"/> 渲染为中间态描述供 agent 阅读。
    /// </summary>
    public JsonObject? JsonSchema { get; set; }

    /// <summary>
    /// 委托表单 POCO 类型（引擎内置定义用，[JsonIgnore] 不序列化）。与 JsonSchema 二选一。
    /// 表单经 <see cref="SchemaNotationRenderer"/> 反射渲染为中间态描述供 agent 阅读。
    /// </summary>
    [JsonIgnore]
    public Type? FormType { get; set; }

    /// <summary>
    /// 专有汇报类型 TypeId 列表。委托必须从这些专有汇报 + 通用汇报（Failure/Impossible/CapabilityGap，常驻自动可用）
    /// 中选择一个汇报类型。空列表表示只有通用汇报可用。
    /// </summary>
    public List<string> ReportDefinitionIds { get; set; } = new();

    /// <summary>后端类型标识（对应 BackendDefinition.TypeId）。默认 "SubAgentBackend"。</summary>
    public string BackendDefinitionId { get; set; } = "SubAgentBackend";

    /// <summary>
    /// 后端配置原始 JSON。经 <see cref="BackendConfigResolver"/> 按 BackendDefinitionId 反序列化为具体配置类。
    /// </summary>
    public JsonObject? BackendConfigJson { get; set; }

    /// <summary>可选工作流程提示词文本。加载时从片段填充（WorkflowPromptFragmentId 解析）。null 表示无。</summary>
    public string? WorkflowPrompt { get; set; }

    /// <summary>工作流程提示词片段 ID 引用。null = 直接内联 WorkflowPrompt。</summary>
    public string? WorkflowPromptFragmentId { get; set; }

    /// <summary>hook 脚本引用：hook 点 → 脚本相对路径（可为空）。</summary>
    public Dictionary<string, string>? Hooks { get; set; }

    /// <summary>
    /// 动态提示词脚本相对路径（可为空，与 Hooks 平行管理，JSON 字段 <c>dynamicPromptScript</c>）。
    /// 加载时由 AssetManager 按资产根目录解析为绝对路径（缺失/越界 → Warning + 置 null）。
    /// 子 agent 初始化 hook（Hooks.onChildCreated）脚本读取本字段，创建 <see cref="DynamicPromptModule"/> 并注册。
    /// </summary>
    public string? DynamicPromptScript { get; set; }
}
