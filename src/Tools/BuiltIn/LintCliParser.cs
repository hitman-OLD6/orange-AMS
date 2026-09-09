using System.Text.RegularExpressions;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 每语言 CLI 命令构建与输出解析（I-Q3 裁决 a：每语言独立解析器，正则为主）。
/// Go 特殊：单文件 `go vet` 需模块上下文，包上下文失败时降级 `gofmt -e`（纯语法检查）。
/// </summary>
public static partial class LintCliParser
{
    /// <summary>构建单文件语法检查命令。返回 (可执行名, 参数)；该语言无可用 CLI 返回 null。</summary>
    public static (string executable, string arguments)? BuildCommand(LintLanguage lang, string filePath)
    {
        switch (lang)
        {
            case LintLanguage.TypeScript:
                var jsx = filePath.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase) ? " --jsx react" : "";
                return ("tsc", $"--noEmit --skipLibCheck --pretty false{jsx} {Quote(filePath)}");
            case LintLanguage.JavaScript:
                // node --check 不支持 JSX；.mjs 需 --input-type，简化直接走内置（BuildCommand 返回 null 由调用方降级）
                if (filePath.EndsWith(".jsx", StringComparison.OrdinalIgnoreCase))
                    return null;
                return ("node", $"--check {Quote(filePath)}");
            case LintLanguage.Python:
                return ("python", $"-m py_compile {Quote(filePath)}");
            case LintLanguage.C:
                return ("gcc", $"-fsyntax-only {Quote(filePath)}");
            case LintLanguage.Cpp:
                return ("g++", $"-fsyntax-only {Quote(filePath)}");
            case LintLanguage.Go:
                return ("go", $"vet {Quote(filePath)}");
            case LintLanguage.Rust:
                return ("rustc", $"--emit=metadata {Quote(filePath)}");
            case LintLanguage.Java:
                return ("javac", Quote(filePath));
            default:
                return null;
        }
    }

    /// <summary>命令名的候选回退列表（如 python → python/python3；gcc → gcc/clang）。</summary>
    public static string[] ExecutableCandidates(string executable) => executable switch
    {
        "python" => new[] { "python", "python3" },
        "gcc" => new[] { "gcc", "clang" },
        "g++" => new[] { "g++", "clang++" },
        _ => new[] { executable },
    };

    /// <summary>解析 CLI 输出为诊断列表。无错误（空输出）返回空列表；有输出但无匹配样本 → 原样文本兜底（rule=cli.raw）。</summary>
    public static List<LintDiagnostic> ParseOutput(LintLanguage lang, string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return new List<LintDiagnostic>();

        var diags = lang switch
        {
            LintLanguage.TypeScript => ParseTsc(output),
            LintLanguage.JavaScript => ParseNodeCheck(output),
            LintLanguage.Python => ParsePython(output),
            LintLanguage.C or LintLanguage.Cpp => ParseGccLike(output),
            LintLanguage.Go => ParseGoLike(output),
            LintLanguage.Rust => ParseRustc(output),
            LintLanguage.Java => ParseJavac(output),
            _ => new List<LintDiagnostic>(),
        };

        if (diags.Count == 0)
            diags.Add(new LintDiagnostic(0, 0, "error", output.Trim(), "cli.raw"));
        return diags;
    }

    /// <summary>判断 Go 的 go vet 输出是否属于"包上下文失败"（单文件无模块上下文），是则应由 gofmt -e 降级。</summary>
    public static bool IsGoVetContextError(string output)
        => output.Contains("no required module provides package", StringComparison.OrdinalIgnoreCase)
        || output.Contains("outside a module", StringComparison.OrdinalIgnoreCase)
        || output.Contains("no go files", StringComparison.OrdinalIgnoreCase);

    // ── 各语言解析器 ──────────────────────────────────────────

    // tsc: file(line,col): error TSxxxx: msg  或  error TSxxxx: msg\n    at file(line,col)
    private static List<LintDiagnostic> ParseTsc(string output)
    {
        var diags = new List<LintDiagnostic>();
        foreach (Match m in TscRegex().Matches(output))
        {
            var sev = m.Groups["severity"].Value.StartsWith("warn", StringComparison.OrdinalIgnoreCase) ? "warning" : "error";
            diags.Add(new LintDiagnostic(
                ParseInt(m.Groups["line"].Value), ParseInt(m.Groups["col"].Value), sev,
                m.Groups["message"].Value.Trim(), "tsc", m.Groups["code"].Value));
        }
        if (diags.Count == 0)
        {
            foreach (Match m in TscAtRegex().Matches(output))
            {
                diags.Add(new LintDiagnostic(
                    ParseInt(m.Groups["line"].Value), ParseInt(m.Groups["col"].Value), "error",
                    m.Groups["message"].Value.Trim(), "tsc", m.Groups["code"].Value));
            }
        }
        return diags;
    }

    // node --check:  path:line\nSyntaxError: msg  或  path:line\nmsg\nSyntaxError: msg2
    private static List<LintDiagnostic> ParseNodeCheck(string output)
    {
        var diags = new List<LintDiagnostic>();
        var lines = output.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var m = PathLineRegex().Match(lines[i]);
            if (!m.Success)
                continue;
            // 取该行之后最近的非空消息行（优先 SyntaxError 行）
            string message = "";
            for (var j = i + 1; j < lines.Length; j++)
            {
                if (string.IsNullOrWhiteSpace(lines[j]))
                    continue;
                message = lines[j].Trim();
                break;
            }
            diags.Add(new LintDiagnostic(ParseInt(m.Groups["line"].Value), 0, "error", message, "node", "SyntaxError"));
            break; // node --check 单文件最多一组错误
        }
        return diags;
    }

    // python -m py_compile:  File "path", line N ...  SyntaxError: msg
    private static List<LintDiagnostic> ParsePython(string output)
    {
        var diags = new List<LintDiagnostic>();
        var lines = output.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var m = PythonFileLineRegex().Match(lines[i]);
            if (!m.Success)
                continue;
            var lineNum = ParseInt(m.Groups["line"].Value);
            string message = "";
            for (var j = i + 1; j < lines.Length; j++)
            {
                if (string.IsNullOrWhiteSpace(lines[j]))
                    continue;
                var t = lines[j].Trim();
                if (t.StartsWith("SyntaxError", StringComparison.Ordinal)
                    || t.StartsWith("IndentationError", StringComparison.Ordinal)
                    || t.StartsWith("Error:", StringComparison.Ordinal))
                {
                    message = t;
                    break;
                }
            }
            diags.Add(new LintDiagnostic(lineNum, 0, "error", message, "py_compile", "SyntaxError"));
        }
        return diags;
    }

    // gcc/clang:  path:line:col: error|warning: msg
    private static List<LintDiagnostic> ParseGccLike(string output)
    {
        var diags = new List<LintDiagnostic>();
        foreach (Match m in GccRegex().Matches(output))
        {
            var sev = m.Groups["severity"].Value.Contains("warning", StringComparison.OrdinalIgnoreCase) ? "warning" : "error";
            diags.Add(new LintDiagnostic(
                ParseInt(m.Groups["line"].Value), ParseInt(m.Groups["col"].Value), sev,
                m.Groups["message"].Value.Trim(), "gcc", m.Groups["code"].Value));
        }
        return diags;
    }

    // gofmt -e / go vet:  path:line:col: msg
    private static List<LintDiagnostic> ParseGoLike(string output)
    {
        var diags = new List<LintDiagnostic>();
        foreach (Match m in GoRegex().Matches(output))
        {
            diags.Add(new LintDiagnostic(
                ParseInt(m.Groups["line"].Value), ParseInt(m.Groups["col"].Value), "error",
                m.Groups["message"].Value.Trim(), "go"));
        }
        return diags;
    }

    // rustc:  error[E0433]: msg\n  --> path:line:col  或  error: msg\n  --> path:line:col
    private static List<LintDiagnostic> ParseRustc(string output)
    {
        var diags = new List<LintDiagnostic>();
        foreach (Match m in RustcRegex().Matches(output))
        {
            var sev = m.Groups["severity"].Value.StartsWith("warn", StringComparison.OrdinalIgnoreCase) ? "warning" : "error";
            diags.Add(new LintDiagnostic(
                ParseInt(m.Groups["line"].Value), ParseInt(m.Groups["col"].Value), sev,
                m.Groups["message"].Value.Trim(), "rustc", m.Groups["code"].Value));
        }
        return diags;
    }

    // javac:  path:line: error: msg  或  path:line:col: error: msg
    private static List<LintDiagnostic> ParseJavac(string output)
    {
        var diags = new List<LintDiagnostic>();
        foreach (Match m in JavacRegex().Matches(output))
        {
            var sev = m.Groups["severity"].Value.StartsWith("warn", StringComparison.OrdinalIgnoreCase) ? "warning" : "error";
            diags.Add(new LintDiagnostic(
                ParseInt(m.Groups["line"].Value), ParseInt(m.Groups["col"].Value), sev,
                m.Groups["message"].Value.Trim(), "javac"));
        }
        return diags;
    }

    // ── 工具方法 ──────────────────────────────────────────────

    private static int ParseInt(string s)
        => int.TryParse(s, out var v) ? v : 0;

    private static string Quote(string path)
        => path.Contains(' ') ? $"\"{path}\"" : path;

    [GeneratedRegex(@"^(?<path>.+)\((?<line>\d+),(?<col>\d+)\): (?<severity>error|warning) (?<code>TS\d+): (?<message>.+)$", RegexOptions.Multiline)]
    private static partial Regex TscRegex();

    [GeneratedRegex(@"^error (?<code>TS\d+): (?<message>.+)\s+at (?<path>.+)\((?<line>\d+),(?<col>\d+)\)$", RegexOptions.Multiline)]
    private static partial Regex TscAtRegex();

    [GeneratedRegex(@"^(?<path>.+):(?<line>\d+)$")]
    private static partial Regex PathLineRegex();

    [GeneratedRegex(@"^\s*File ""(?<path>.+)"", line (?<line>\d+)", RegexOptions.Multiline)]
    private static partial Regex PythonFileLineRegex();

    [GeneratedRegex(@"^(?<path>.+):(?<line>\d+):(?<col>\d+): (?<severity>error|warning|fatal error): (?<message>.+)$", RegexOptions.Multiline)]
    private static partial Regex GccRegex();

    [GeneratedRegex(@"^(?<path>.+):(?<line>\d+):(?<col>\d+): (?<message>.+)$", RegexOptions.Multiline)]
    private static partial Regex GoRegex();

    [GeneratedRegex(@"(?<severity>error|warning)(?:\[(?<code>[A-Z]\d+)\])?: (?<message>.+)\r?\n\s+-->\s+(?<path>.+):(?<line>\d+):(?<col>\d+)")]
    private static partial Regex RustcRegex();

    [GeneratedRegex(@"^(?<path>.+):(?<line>\d+)(?::(?<col>\d+))?: (?<severity>error|warning): (?<message>.+)$", RegexOptions.Multiline)]
    private static partial Regex JavacRegex();
}
