using System.ComponentModel;

namespace Orange.Ams;

// ── POCO 表单 ──────────────────────────────────────────────

/// <summary>项目规划委托表单。</summary>
public class ProjectPlanningForm
{
    [Description("项目主需求描述")]
    public string Task { get; set; } = "";
    [Description("需求细则列表")]
    public List<string>? Requirements { get; set; }
    [Description("现有上下文（可选，如已有代码/架构/约束等）")]
    public string? ExistingContext { get; set; }
}

/// <summary>项目完成汇报表单。</summary>
public class ProjectCompletionReportForm
{
    [Description("完成状态（success/partial/failure）")]
    public string Status { get; set; } = "";
    [Description("项目概述")]
    public string Summary { get; set; } = "";
    [Description("产出文件列表")]
    public string[] Files { get; set; } = [];
    [Description("运行方式（可选）")]
    public string? HowToRun { get; set; }
    [Description("遗留问题（可选）")]
    public string? RemainingIssues { get; set; }
}

// ── 汇报定义 ───────────────────────────────────────────────

/// <summary>
/// 项目完成汇报--项目规划者的专属汇报类型。
/// Phase 3 结束后由规划者经 SubmitReport 提交。
/// </summary>
public static class ProjectCompletionReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "ProjectCompletionReport",
        Name = "项目完成汇报",
        Description = "项目规划者完成三阶段工作后的结构化汇报",
        FormType = typeof(ProjectCompletionReportForm),
    };
}
