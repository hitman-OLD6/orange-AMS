using Orange.Ams.Tools.BuiltIn;

using Xunit;

namespace Orange.Ams.Tests;

/// <summary>
/// linter 核心单元测试：语言检测、CLI 样本输出解析、内置轻量检查、C#/.csx Roslyn 检查。
/// CLI 解析用样本输出驱动，不调用外部命令（与环境无关）。
/// </summary>
public class LintCoreTests
{
    // ═══════════════════════════════════════════
    //  语言检测
    // ═══════════════════════════════════════════

    [Theory]
    [InlineData("a.cs", LintLanguage.CSharp)]
    [InlineData("a.csx", LintLanguage.Csx)]
    [InlineData("a.ts", LintLanguage.TypeScript)]
    [InlineData("a.tsx", LintLanguage.TypeScript)]
    [InlineData("a.js", LintLanguage.JavaScript)]
    [InlineData("a.jsx", LintLanguage.JavaScript)]
    [InlineData("a.mjs", LintLanguage.JavaScript)]
    [InlineData("a.py", LintLanguage.Python)]
    [InlineData("a.c", LintLanguage.C)]
    [InlineData("a.h", LintLanguage.C)]
    [InlineData("a.cpp", LintLanguage.Cpp)]
    [InlineData("a.hpp", LintLanguage.Cpp)]
    [InlineData("a.go", LintLanguage.Go)]
    [InlineData("a.rs", LintLanguage.Rust)]
    [InlineData("a.java", LintLanguage.Java)]
    [InlineData("a.html", LintLanguage.Html)]
    [InlineData("a.htm", LintLanguage.Html)]
    [InlineData("a.css", LintLanguage.Css)]
    public void Detect_扩展名映射(string path, LintLanguage expected)
        => Assert.Equal(expected, LintLanguageDetector.Detect(path));

    [Fact]
    public void Detect_大小写不敏感()
        => Assert.Equal(LintLanguage.CSharp, LintLanguageDetector.Detect("A.CS"));

    [Fact]
    public void Detect_未知扩展名返回Null()
        => Assert.Null(LintLanguageDetector.Detect("a.txt"));

    [Theory]
    [InlineData("csharp", true)]
    [InlineData("cs", true)]
    [InlineData("csx", true)]
    [InlineData("typescript", true)]
    [InlineData("javascript", true)]
    [InlineData("python", true)]
    [InlineData("c", true)]
    [InlineData("cpp", true)]
    [InlineData("go", true)]
    [InlineData("rust", true)]
    [InlineData("java", true)]
    [InlineData("html", true)]
    [InlineData("css", true)]
    [InlineData("unknown", false)]
    public void TryParse_合法语言名(string name, bool expected)
        => Assert.Equal(expected, LintLanguageDetector.TryParse(name, out _));

    // ═══════════════════════════════════════════
    //  CLI 样本输出解析
    // ═══════════════════════════════════════════

    [Fact]
    public void ParseOutput_tsc格式()
    {
        var diags = LintCliParser.ParseOutput(LintLanguage.TypeScript,
            "src/app.ts(10,5): error TS2304: Cannot find name 'foo'.\n");
        var d = Assert.Single(diags);
        Assert.Equal(10, d.Line);
        Assert.Equal(5, d.Column);
        Assert.Equal("error", d.Severity);
        Assert.Equal("TS2304", d.Code);
        Assert.Contains("Cannot find name", d.Message);
    }

    [Fact]
    public void ParseOutput_nodeCheck格式()
    {
        var diags = LintCliParser.ParseOutput(LintLanguage.JavaScript,
            "C:\\proj\\a.js:3\nSyntaxError: Unexpected token '}'\n    at ...\n");
        var d = Assert.Single(diags);
        Assert.Equal(3, d.Line);
        Assert.Equal("error", d.Severity);
        Assert.Contains("Unexpected token", d.Message);
    }

    [Fact]
    public void ParseOutput_python格式()
    {
        var diags = LintCliParser.ParseOutput(LintLanguage.Python,
            "  File \"C:\\proj\\a.py\", line 2\n    print(\n         ^\nSyntaxError: '(' was never closed\n");
        var d = Assert.Single(diags);
        Assert.Equal(2, d.Line);
        Assert.Equal("error", d.Severity);
        Assert.Contains("SyntaxError", d.Message);
    }

    [Fact]
    public void ParseOutput_gcc格式()
    {
        var diags = LintCliParser.ParseOutput(LintLanguage.C,
            "main.c:3:5: error: 'x' undeclared (first use in this function)\nmain.c:4:7: warning: unused variable 'y'\n");
        Assert.Equal(2, diags.Count);
        Assert.Equal("error", diags[0].Severity);
        Assert.Equal(3, diags[0].Line);
        Assert.Equal(5, diags[0].Column);
        Assert.Equal("warning", diags[1].Severity);
    }

    [Fact]
    public void ParseOutput_goFormat()
    {
        var diags = LintCliParser.ParseOutput(LintLanguage.Go, "a.go:4:2: expected ';', found '}'\n");
        var d = Assert.Single(diags);
        Assert.Equal(4, d.Line);
        Assert.Equal(2, d.Column);
    }

    [Fact]
    public void ParseOutput_rustc格式()
    {
        var diags = LintCliParser.ParseOutput(LintLanguage.Rust,
            "error[E0433]: failed to resolve: use of undeclared crate or module `foo`\n  --> src/main.rs:5:9\n");
        var d = Assert.Single(diags);
        Assert.Equal(5, d.Line);
        Assert.Equal(9, d.Column);
        Assert.Equal("E0433", d.Code);
    }

    [Fact]
    public void ParseOutput_javac格式()
    {
        var diags = LintCliParser.ParseOutput(LintLanguage.Java, "A.java:7: error: cannot find symbol\n");
        var d = Assert.Single(diags);
        Assert.Equal(7, d.Line);
        Assert.Equal("error", d.Severity);
    }

    [Fact]
    public void ParseOutput_无匹配样本_原样文本兜底()
    {
        var diags = LintCliParser.ParseOutput(LintLanguage.Java, "garbage output line\n");
        var d = Assert.Single(diags);
        Assert.Equal("cli.raw", d.Rule);
    }

    [Fact]
    public void ParseOutput_空输出_无诊断()
        => Assert.Empty(LintCliParser.ParseOutput(LintLanguage.Java, ""));

    [Fact]
    public void IsGoVetContextError_识别包上下文失败()
    {
        Assert.True(LintCliParser.IsGoVetContextError("go: no required module provides package a.go; to add it: go get"));
        Assert.False(LintCliParser.IsGoVetContextError("a.go:3:1: expected declaration, found xyz"));
    }

    [Fact]
    public void BuildCommand_jsx无CLI()
        => Assert.Null(LintCliParser.BuildCommand(LintLanguage.JavaScript, "a.jsx"));

    // ═══════════════════════════════════════════
    //  内置轻量检查（fallback）
    // ═══════════════════════════════════════════

    [Fact]
    public void Fallback_合法代码无诊断()
        => Assert.Empty(LintFallbackChecker.Check("class X { void M() { var x = 1; } }", LintLanguage.CSharp));

    [Fact]
    public void Fallback_未闭合括号_截断检测()
    {
        var diags = LintFallbackChecker.Check("class X { void M( { }", LintLanguage.CSharp);
        Assert.Contains(diags, d => d.Rule == "lint.truncated");
    }

    [Fact]
    public void Fallback_字符串内括号不误报()
        => Assert.Empty(LintFallbackChecker.Check("var s = \"text with { brace } and ( paren\";", LintLanguage.CSharp));

    [Fact]
    public void Fallback_未闭合字符串()
    {
        var diags = LintFallbackChecker.Check("var s = \"unclosed", LintLanguage.CSharp);
        Assert.Contains(diags, d => d.Rule == "lint.unclosed-string");
    }

    [Fact]
    public void Fallback_未闭合块注释()
    {
        var diags = LintFallbackChecker.Check("/* unclosed", LintLanguage.CSharp);
        Assert.Contains(diags, d => d.Rule == "lint.unclosed-comment");
    }

    [Fact]
    public void Fallback_python行注释不误报()
        => Assert.Empty(LintFallbackChecker.Check("# comment { not code\nx = 1", LintLanguage.Python));

    [Fact]
    public void Fallback_多余右括号()
    {
        var diags = LintFallbackChecker.Check("}", LintLanguage.CSharp);
        Assert.Contains(diags, d => d.Rule == "lint.brace-mismatch");
    }

    [Fact]
    public void Fallback_三引号多行字符串不误报()
        => Assert.Empty(LintFallbackChecker.Check("var s = \"\"\"\nline1 {\nline2\n\"\"\";", LintLanguage.CSharp));

    // ═══════════════════════════════════════════
    //  C#/.csx Roslyn 检查
    // ═══════════════════════════════════════════

    [Fact]
    public void Csx_顶层语句合法无假错误()
    {
        // 脚本编译无隐式 using，需显式 using System（与真实 .csx 工具脚本一致）
        var diags = LintCSharpChecker.CheckCsx("t.csx", "using System;\nvar x = 1;\nConsole.WriteLine(x);");
        Assert.False(diags.Any(d => d.Severity == "error"),
            string.Join(" | ", diags.Select(d => $"{d.Code}:{d.Message}")));
    }

    [Fact]
    public void Csx_语法错误诊断()
    {
        var diags = LintCSharpChecker.CheckCsx("t.csx", "var x = ;");
        Assert.True(diags.Any(d => d.Severity == "error"),
            string.Join(" | ", diags.Select(d => $"{d.Code}:{d.Message}")));
    }

    [Fact]
    public void SingleSyntax_语法错误诊断()
    {
        var diags = LintCSharpChecker.CheckSingleSyntax("t.cs", "class X { void M( { }");
        Assert.Contains(diags, d => d.Severity == "error");
    }

    [Fact]
    public void SingleSyntax_合法代码无诊断()
        => Assert.Empty(LintCSharpChecker.CheckSingleSyntax("t.cs", "class X { void M() { } }"));

    [Fact]
    public void Compilation_多文件_类型缺失归类引用标注()
    {
        var dir = CreateTempDir();
        try
        {
            var a = Path.Combine(dir, "a.cs");
            var b = Path.Combine(dir, "b.cs");
            var files = new List<string> { a, b };
            var contents = new List<string>
            {
                "class A { MissingType field; }",
                "class B { }",
            };
            var byFile = LintCSharpChecker.CheckCompilation(files, contents);
            var diags = byFile.Values.SelectMany(v => v).ToList();
            // CS0246 类型缺失 → 归类"可能缺少项目引用"标注
            var cs0246 = diags.FirstOrDefault(d => d.Code == "CS0246");
            Assert.NotNull(cs0246);
            Assert.Contains("缺少项目引用", cs0246.Message);
        }
        finally { TryDeleteDir(dir); }
    }

    [Fact]
    public void Compilation_多文件_语法错误不标注()
    {
        var dir = CreateTempDir();
        try
        {
            var a = Path.Combine(dir, "a.cs");
            var files = new List<string> { a };
            var contents = new List<string> { "class A { void M( { }" };
            var byFile = LintCSharpChecker.CheckCompilation(files, contents);
            Assert.Contains(byFile.Values.SelectMany(v => v), d => d.Severity == "error");
        }
        finally { TryDeleteDir(dir); }
    }

    // ═══════════════════════════════════════════
    //  跨命名空间/引用解析修复（2026-08-13）
    // ═══════════════════════════════════════════

    [Fact]
    public void Compilation_跨命名空间引用_不误报()
    {
        // 无项目组（临时目录无 csproj）：A.cs 定义类型，B.cs 经 using 跨命名空间引用 → 不报 CS0246
        var dir = CreateTempDir();
        try
        {
            var a = Path.Combine(dir, "A.cs");
            var b = Path.Combine(dir, "B.cs");
            File.WriteAllText(a, "namespace Lib { public class Widget { } }");
            File.WriteAllText(b, "using Lib; class B { Widget w = new(); }");
            var files = new List<string> { a, b };
            var contents = files.Select(File.ReadAllText).ToList();
            var byFile = LintCSharpChecker.CheckCompilation(files, contents);
            var diags = byFile.Values.SelectMany(v => v).ToList();
            Assert.DoesNotContain(diags, d => d.Code == "CS0246");
            Assert.DoesNotContain(diags, d => d.Code == "CS0103");
        }
        finally { TryDeleteDir(dir); }
    }

    [Fact]
    public void Compilation_隐式using基础类型_不误报()
    {
        // 无显式 using，靠注入的 global using 解析 BCL 基础类型（List/FileInfo）→ 不报 CS0246/CS0103
        var dir = CreateTempDir();
        try
        {
            var a = Path.Combine(dir, "A.cs");
            File.WriteAllText(a, "class A { void M() { var l = new List<int>(); var f = new System.IO.FileInfo(\"x\"); } }");
            var files = new List<string> { a };
            var contents = new List<string> { File.ReadAllText(a) };
            var byFile = LintCSharpChecker.CheckCompilation(files, contents);
            var diags = byFile.Values.SelectMany(v => v).ToList();
            Assert.DoesNotContain(diags, d => d.Code == "CS0246");
            Assert.DoesNotContain(diags, d => d.Code == "CS0103");
            Assert.DoesNotContain(diags, d => d.Code == "CS8632");
        }
        finally { TryDeleteDir(dir); }
    }

    [Fact]
    public void Compilation_无csproj目录补全_同目录类型不误报()
    {
        // 无 csproj 组：只请求 a/c，a 引用 b 定义的类型 → 目录补全后不报 CS0246（I-Q2 裁决）
        var dir = CreateTempDir();
        try
        {
            var a = Path.Combine(dir, "a.cs");
            var b = Path.Combine(dir, "b.cs");
            var c = Path.Combine(dir, "c.cs");
            File.WriteAllText(a, "class A { B b = new B(); }");
            File.WriteAllText(b, "class B { }");
            File.WriteAllText(c, "class C { }");
            var byFile = LintCSharpChecker.CheckCompilation(
                new List<string> { a, c },
                new List<string> { File.ReadAllText(a), File.ReadAllText(c) });
            var diags = byFile.Values.SelectMany(v => v).ToList();
            Assert.DoesNotContain(diags, d => d.Code == "CS0246");
        }
        finally { TryDeleteDir(dir); }
    }

    [Fact]
    public void Compilation_跨项目引用_目标未构建不误报()
    {
        // 有 csproj 组：Core 引用未构建的 Interfaces → 源码补全后不报 CS0246（I-Q1 裁决）
        var root = CreateTempDir();
        try
        {
            var interfacesDir = Path.Combine(root, "Interfaces");
            Directory.CreateDirectory(interfacesDir);
            File.WriteAllText(Path.Combine(interfacesDir, "Interfaces.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>Interfaces</AssemblyName></PropertyGroup></Project>");
            var ifaceFile = Path.Combine(interfacesDir, "IEventPipeline.cs");
            File.WriteAllText(ifaceFile, "namespace Interfaces { public interface IEventPipeline { void Run(); } }");

            var coreDir = Path.Combine(root, "Core");
            Directory.CreateDirectory(coreDir);
            File.WriteAllText(Path.Combine(coreDir, "Core.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>Core</AssemblyName></PropertyGroup>" +
                "<ItemGroup><ProjectReference Include=\"..\\Interfaces\\Interfaces.csproj\" /></ItemGroup></Project>");
            var coreFile = Path.Combine(coreDir, "EventPipeline.cs");
            File.WriteAllText(coreFile, "using Interfaces; public class EventPipeline : IEventPipeline { public void Run() { } }");

            var byFile = LintCSharpChecker.CheckCompilation(
                new List<string> { ifaceFile, coreFile },
                new List<string> { File.ReadAllText(ifaceFile), File.ReadAllText(coreFile) });
            var diags = byFile.Values.SelectMany(v => v).ToList();
            Assert.DoesNotContain(diags, d => d.Code is "CS0246" or "CS0234");
        }
        finally { TryDeleteDir(root); }
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ams-lint-core-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch { /* 忽略 */ }
    }
}
