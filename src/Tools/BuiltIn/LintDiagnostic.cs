namespace Orange.Ams.Tools.BuiltIn;

/// <summary>检查模式——结果可信度标注（Q3c/I-Q4c 裁决）。</summary>
public enum LintMode
{
    /// <summary>外部 CLI 完整检查。</summary>
    Full,
    /// <summary>外部 CLI 缺失/不可用，降级内置轻量检查。</summary>
    Fallback,
    /// <summary>该语言本来就内置检查（HTML/CSS）。</summary>
    Builtin,
}

/// <summary>单条诊断。</summary>
public sealed class LintDiagnostic
{
    /// <summary>行号（1-based，未知为 0）。</summary>
    public int Line { get; }
    /// <summary>列号（1-based，未知为 0）。</summary>
    public int Column { get; }
    /// <summary>严重度：error / warning / info。</summary>
    public string Severity { get; }
    /// <summary>诊断消息。</summary>
    public string Message { get; }
    /// <summary>规则/类别标识（如 csharp.cs1002、lint.brace-mismatch、cli.raw）。</summary>
    public string Rule { get; }
    /// <summary>编译器错误码（可选，如 CS0103、TS2304）。</summary>
    public string? Code { get; }

    public LintDiagnostic(int line, int column, string severity, string message, string rule, string? code = null)
    {
        Line = line;
        Column = column;
        Severity = severity;
        Message = message ?? throw new ArgumentNullException(nameof(message));
        Rule = rule ?? throw new ArgumentNullException(nameof(rule));
        Code = code;
    }

    /// <summary>复制并追加"疑似缺少项目引用"标注（编译级引用类错误码归类，I-Q1 裁决）。</summary>
    public LintDiagnostic WithSuspectedMissingReference()
        => new(Line, Column, Severity, $"{Message}（该错误可能源于缺少项目引用而非代码本身）", Rule, Code);
}

/// <summary>单个文件的检查结果。</summary>
public sealed class LintFileResult
{
    /// <summary>工作区相对路径（正斜杠）。</summary>
    public string File { get; }
    /// <summary>检查模式（full/fallback/builtin）。</summary>
    public LintMode Mode { get; }
    /// <summary>语言名（小写）。</summary>
    public string Language { get; }
    /// <summary>诊断列表。</summary>
    public List<LintDiagnostic> Diagnostics { get; }
    /// <summary>是否超时（部分结果）。</summary>
    public bool TimedOut { get; }

    public LintFileResult(string file, LintMode mode, string language, List<LintDiagnostic> diagnostics, bool timedOut = false)
    {
        File = file;
        Mode = mode;
        Language = language;
        Diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        TimedOut = timedOut;
    }
}
