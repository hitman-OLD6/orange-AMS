using System.ComponentModel;
using System.Text.Json;

namespace Orange.Ams;

// ── POCO 表单 ──────────────────────────────────────────────

public class CodeSearchForm
{
    [Description("要搜索的符号/函数/类名或关键词")]
    public string Target { get; set; } = "";
    [Description("搜索范围（可选，限定目录/文件类型）")]
    public string? Scope { get; set; }
    [Description("搜索目标说明（为什么找它）")]
    public string? Purpose { get; set; }
}

public class WebSummaryForm
{
    [Description("要总结的网页 URL")]
    public string Url { get; set; } = "";
    [Description("总结要点/待回答问题")]
    public List<string>? Points { get; set; }
}

// ── 委托类型定义 ────────────────────────────────────────────

/// <summary>
/// 代码搜索委托--快速代码搜索，绑定 CodeSearcherRole。
/// 用于定位文件、符号位置、搜索关键词分布等快速查找任务。不做深度分析。
/// </summary>
public static class CodeSearchDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "CodeSearch",
        Name = "代码搜索委托",
        Description = "快速代码搜索任务。定位文件、符号位置、关键词分布。不做深度代码分析。",
        DelegationCategory = DelegationCategory.Delivery,
        BackendConfigJson = JsonSerializer.SerializeToNode(new SubAgentBackendConfig { BoundRoleId = "CodeSearcherRole" }, DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string> { "CodeSearchResult" },
        FormType = typeof(CodeSearchForm),
        WorkflowPrompt = """
            ## 代码搜索流程
            1. 分析目标：从 Target/Purpose 提炼搜索关键词，规划搜索条件
            2. 执行搜索：SearchFiles/SearchContent 定位相关文件
            3. 粗读：快速阅读文件（文件头部、类/函数声明），不需要逐行阅读实现
            4. 汇总：文件路径列表 + 各文件简要说明
            """,
    };
}

/// <summary>
/// 网页总结委托--单网页抓取与结构化总结，绑定 WebSummarizerRole。
/// 用于快速理解单个网页的内容，产出结构化总结报告。
/// </summary>
public static class WebSummaryDelegation
{
    public static DelegationDefinition Definition { get; } = new DelegationDefinition
    {
        TypeId = "WebSummary",
        Name = "网页总结委托",
        Description = "单网页抓取与结构化总结任务。抓取指定网页、提取正文、按总结要点产出结构化总结报告。",
        DelegationCategory = DelegationCategory.Delivery,
        BackendConfigJson = JsonSerializer.SerializeToNode(new SubAgentBackendConfig { BoundRoleId = "WebSummarizerRole" }, DefinitionsJsonOptions.Options)?.AsObject(),
        ReportDefinitionIds = new List<string> { "WebSummaryResult" },
        FormType = typeof(WebSummaryForm),
        WorkflowPrompt = """
            ## 网页总结流程
            1. FetchWebPage 抓取目标网页，正文全文落地到本地文件（outputs/web/ 目录）
            2. 阅读落地正文，按委托中的总结要点/待回答问题组织内容
            3. 产出结构化总结报告（总结摘要、关键要点、不确定信息）
            4. 正文过长时分段/滚动阅读，不要只读一部分就下结论
            5. 网页内容无法获取时明确汇报失败原因，不编造内容
            """,
    };
}
