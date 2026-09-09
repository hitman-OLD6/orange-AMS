namespace Orange.Ams.Tools.BuiltIn;

/// <summary>linter 支持的语言枚举。</summary>
public enum LintLanguage
{
    CSharp,     // .cs
    Csx,        // .csx
    TypeScript, // .ts / .tsx
    JavaScript, // .js / .jsx / .mjs / .cjs
    Python,     // .py
    C,          // .c / .h
    Cpp,        // .cpp / .cc / .cxx / .hpp / .hh / .hxx
    Go,         // .go
    Rust,       // .rs
    Java,       // .java
    Html,       // .html / .htm
    Css,        // .css
}

/// <summary>语言检测——扩展名 → 语言映射，供单文件检测与目录过滤共用。</summary>
public static class LintLanguageDetector
{
    private static readonly Dictionary<string, LintLanguage> s_extensionMap = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = LintLanguage.CSharp,
        [".csx"] = LintLanguage.Csx,
        [".ts"] = LintLanguage.TypeScript,
        [".tsx"] = LintLanguage.TypeScript,
        [".js"] = LintLanguage.JavaScript,
        [".jsx"] = LintLanguage.JavaScript,
        [".mjs"] = LintLanguage.JavaScript,
        [".cjs"] = LintLanguage.JavaScript,
        [".py"] = LintLanguage.Python,
        [".c"] = LintLanguage.C,
        [".h"] = LintLanguage.C,
        [".cpp"] = LintLanguage.Cpp,
        [".cc"] = LintLanguage.Cpp,
        [".cxx"] = LintLanguage.Cpp,
        [".hpp"] = LintLanguage.Cpp,
        [".hh"] = LintLanguage.Cpp,
        [".hxx"] = LintLanguage.Cpp,
        [".go"] = LintLanguage.Go,
        [".rs"] = LintLanguage.Rust,
        [".java"] = LintLanguage.Java,
        [".html"] = LintLanguage.Html,
        [".htm"] = LintLanguage.Html,
        [".css"] = LintLanguage.Css,
    };

    /// <summary>按扩展名检测语言，未知扩展名返回 null。</summary>
    public static LintLanguage? Detect(string path)
        => s_extensionMap.TryGetValue(Path.GetExtension(path), out var lang) ? lang : null;

    /// <summary>语言对应的扩展名列表（目录过滤用）。</summary>
    public static string[] Extensions(LintLanguage lang) => lang switch
    {
        LintLanguage.CSharp => new[] { ".cs" },
        LintLanguage.Csx => new[] { ".csx" },
        LintLanguage.TypeScript => new[] { ".ts", ".tsx" },
        LintLanguage.JavaScript => new[] { ".js", ".jsx", ".mjs", ".cjs" },
        LintLanguage.Python => new[] { ".py" },
        LintLanguage.C => new[] { ".c", ".h" },
        LintLanguage.Cpp => new[] { ".cpp", ".cc", ".cxx", ".hpp", ".hh", ".hxx" },
        LintLanguage.Go => new[] { ".go" },
        LintLanguage.Rust => new[] { ".rs" },
        LintLanguage.Java => new[] { ".java" },
        LintLanguage.Html => new[] { ".html", ".htm" },
        LintLanguage.Css => new[] { ".css" },
        _ => Array.Empty<string>(),
    };

    /// <summary>全部支持的语言扩展名（含点，大小写不敏感匹配）。</summary>
    public static string[] AllExtensions => s_extensionMap.Keys.ToArray();

    /// <summary>支持的扩展名（无点，用于工具参数提示）。</summary>
    public static string[] AllExtensionNames => s_extensionMap.Keys
        .Select(e => e.TrimStart('.')).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>从字符串解析语言（language 参数合法值），失败返回 false。</summary>
    public static bool TryParse(string name, out LintLanguage lang)
    {
        switch (name.Trim().ToLowerInvariant())
        {
            case "csharp" or "cs": lang = LintLanguage.CSharp; return true;
            case "csx": lang = LintLanguage.Csx; return true;
            case "typescript" or "ts": lang = LintLanguage.TypeScript; return true;
            case "javascript" or "js": lang = LintLanguage.JavaScript; return true;
            case "python" or "py": lang = LintLanguage.Python; return true;
            case "c": lang = LintLanguage.C; return true;
            case "cpp" or "c++" or "cc": lang = LintLanguage.Cpp; return true;
            case "go" or "golang": lang = LintLanguage.Go; return true;
            case "rust" or "rs": lang = LintLanguage.Rust; return true;
            case "java": lang = LintLanguage.Java; return true;
            case "html": lang = LintLanguage.Html; return true;
            case "css": lang = LintLanguage.Css; return true;
            default: lang = default; return false;
        }
    }

    /// <summary>合法语言名（用于错误提示）。</summary>
    public static string ValidNames => "csharp/csx/typescript/javascript/python/c/cpp/go/rust/java/html/css";
}
