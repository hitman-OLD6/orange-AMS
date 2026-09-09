using System.ComponentModel;

namespace Orange.Ams;

// ═══════════════════════════════════════════════════════════
//  测试项目规划者--委托表单 + 汇报表单 POCO + 汇报定义
// ═══════════════════════════════════════════════════════════

// ── POCO 表单 ──────────────────────────────────────────────

/// <summary>测试项目规划委托表单。</summary>
public class TestProjectPlanningForm
{
    [Description("测试目标描述")]
    public string Task { get; set; } = "";
    [Description("测试范围（目录/模块/功能域）")]
    public string? Scope { get; set; }
    [Description("需求细则列表")]
    public List<string>? Requirements { get; set; }
}

/// <summary>测试项目完成汇报表单。</summary>
public class TestProjectCompletionReportForm
{
    [Description("完成状态（success/partial/failure）")]
    public string Status { get; set; } = "";
    [Description("测试构建概述")]
    public string Summary { get; set; } = "";
    [Description("本次测试达到的需求列表")]
    public List<string> TestedRequirements { get; set; } = [];
    [Description("测试要点列表+通过/失败状态")]
    public string[] TestPoints { get; set; } = [];
    [Description("设计/架构问题列表，每项含描述+严重程度+位置引用")]
    public string[] Issues { get; set; } = [];
    [Description("遗留问题（可选）")]
    public string? RemainingIssues { get; set; }
}

// ── 汇报定义 ───────────────────────────────────────────────

/// <summary>
/// 测试项目完成汇报--测试项目规划者的专属汇报类型。
/// Stage 3 结束后由规划者经 SubmitReport 提交。
/// </summary>
public static class TestProjectCompletionReportDefinition
{
    public static ReportDefinition Definition { get; } = new ReportDefinition
    {
        TypeId = "TestProjectCompletionReport",
        Name = "测试项目完成汇报",
        Description = "测试项目规划者完成三阶段工作后的结构化汇报",
        FormType = typeof(TestProjectCompletionReportForm),
    };
}
