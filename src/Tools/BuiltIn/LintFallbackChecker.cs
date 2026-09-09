namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 内置轻量检查（I-Q4b 裁决 a：按语言感知字符串/注释边界的状态机扫描）——
/// 括号配对（{}/[]/()）、字符串/引号配对（含 C# `"""` / Python `'''`）、注释配对（//、/* */、#）、
/// 截断检测（EOF 未闭合块/字符串/注释）。外部 CLI 缺失或该语言无 CLI 时兜底。
/// </summary>
public static class LintFallbackChecker
{
    public static List<LintDiagnostic> Check(string code, LintLanguage lang)
    {
        var diags = new List<LintDiagnostic>();
        var stack = new Stack<(char Ch, int Line, int Col)>();

        char? quote = null;        // 当前字符串定界符（" ' `）
        bool tripleQuote = false;  // """ / ''' 多行字符串
        bool inLineComment = false;
        bool inBlockComment = false;
        var quoteStart = (line: 0, col: 0);

        var line = 1;
        var col = 1;
        var i = 0;
        var len = code.Length;

        while (i < len)
        {
            var c = code[i];
            var next = i + 1 < len ? code[i + 1] : '\0';
            var next2 = i + 2 < len ? code[i + 2] : '\0';

            if (inLineComment)
            {
                if (c == '\n')
                    inLineComment = false;
            }
            else if (inBlockComment)
            {
                if (c == '*' && next == '/')
                {
                    inBlockComment = false;
                    i++;
                    col++;
                }
            }
            else if (quote is not null)
            {
                if (tripleQuote)
                {
                    if (c == quote && next == quote && next2 == quote)
                    {
                        quote = null;
                        tripleQuote = false;
                        i += 2;
                        col += 2;
                    }
                }
                else if (c == '\\')
                {
                    i++;
                    col++; // 跳过转义字符
                }
                else if (c == quote)
                {
                    quote = null;
                }
            }
            else
            {
                // 行注释
                if (IsLineCommentStart(lang, c, next))
                {
                    inLineComment = true;
                    i++;
                    col++;
                }
                // 块注释 /* */
                else if (c == '/' && next == '*')
                {
                    inBlockComment = true;
                    i++;
                    col++;
                }
                // 字符串/引号
                else if (IsStringQuote(c))
                {
                    quote = c;
                    tripleQuote = IsTripleQuoteStart(code, i);
                    quoteStart = (line, col);
                    if (tripleQuote)
                    {
                        i += 2;
                        col += 2;
                    }
                }
                // 括号配对
                else if (c is '{' or '[' or '(')
                {
                    stack.Push((c, line, col));
                }
                else if (c is '}' or ']' or ')')
                {
                    if (stack.Count == 0)
                    {
                        diags.Add(new LintDiagnostic(line, col, "error", $"多余的右括号 '{c}'", "lint.brace-mismatch"));
                    }
                    else
                    {
                        var top = stack.Pop();
                        if (!Matches(top.Ch, c))
                        {
                            diags.Add(new LintDiagnostic(
                                line, col, "error",
                                $"括号不匹配：'{top.Ch}'（第 {top.Line} 行第 {top.Col} 列开始）与 '{c}'", "lint.brace-mismatch"));
                        }
                    }
                }
            }

            i++;
            if (c == '\n')
            {
                line++;
                col = 1;
            }
            else
            {
                col++;
            }
        }

        // EOF 检查
        if (quote is not null)
        {
            var what = tripleQuote ? "多行字符串" : "字符串";
            diags.Add(new LintDiagnostic(quoteStart.line, quoteStart.col, "error", $"{what}未闭合（起始 {quoteStart.line}:{quoteStart.col}）", "lint.unclosed-string"));
        }
        if (inBlockComment)
        {
            diags.Add(new LintDiagnostic(line, col, "error", "块注释 /* 未闭合", "lint.unclosed-comment"));
        }
        if (inLineComment)
        {
            // 文件末尾处于行注释中属于正常（无换行），不报错
        }
        if (stack.Count > 0)
        {
            var top = stack.Pop();
            diags.Add(new LintDiagnostic(
                line, col, "error",
                $"代码可能在文件末尾被截断：'{top.Ch}'（第 {top.Line} 行第 {top.Col} 列）未闭合", "lint.truncated"));
        }

        return diags;
    }

    private static bool Matches(char open, char close) => open switch
    {
        '{' => close == '}',
        '[' => close == ']',
        '(' => close == ')',
        _ => false,
    };

    /// <summary>行注释开始判断：Python 用 #；CSS 无行注释；其余支持 //。</summary>
    private static bool IsLineCommentStart(LintLanguage lang, char c, char next)
    {
        if (lang == LintLanguage.Python)
            return c == '#';
        if (lang == LintLanguage.Css)
            return false;
        return c == '/' && next == '/';
    }

    /// <summary>字符串定界符：双引号/单引号/反引号。</summary>
    private static bool IsStringQuote(char c)
        => c is '"' or '\'' or '`';

    /// <summary>是否三引号多行字符串开始（C# 的 """、Python 的 ''' 或 """）。</summary>
    private static bool IsTripleQuoteStart(string code, int i)
        => i + 2 < code.Length
           && code[i + 1] == code[i]
           && code[i + 2] == code[i]
           && code[i] is '"' or '\'';
}
