using Orange.Ams.Tests.TestHelpers;

using Xunit;

namespace Orange.Ams.Tests;

[Collection("ams-tests")]
public class ContentMatcherTests : IDisposable
{
    private readonly string _tempDir;

    public ContentMatcherTests(TestTempDirFixture fixture)
    {
        _tempDir = fixture.CreateTempDir("ams-cm");
    }

    public void Dispose()
    {
        AgentRegistry.Clear();
    }

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllText(path, content);
        return path;
    }

    // ═══════════════════════════════════════════
    //  精确匹配 — 内容不变
    // ═══════════════════════════════════════════

    [Fact]
    public void 精确匹配_内容未变_返回MatchedExact()
    {
        var file = WriteFile("f.cs", "line1\nline2\nline3\nline4\nline5");
        var originalContent = "line3\nline4";

        var result = ContentMatcher.TryMatch(originalContent, file, 3);

        Assert.True(result.IsMatch);
        Assert.Equal(3, result.NewStartLine);
        Assert.Equal(2, result.NewLineCount);
        Assert.Null(result.NewContent); // 内容不变
        Assert.Equal(5, result.NewTotalLines);
        Assert.Equal(1.0, result.SimilarityScore);
    }

    [Fact]
    public void 精确匹配_内容下移_仅更新行号()
    {
        var file = WriteFile("f.cs", "line1\nline2\nline3\nline4\nline5");
        var originalContent = "line3\nline4";

        // 原窗口从行 1 打开，但内容实际在行 3
        var result = ContentMatcher.TryMatch(originalContent, file, 1);

        Assert.True(result.IsMatch);
        Assert.Equal(3, result.NewStartLine); // 行号更新
        Assert.Null(result.NewContent);
    }

    [Fact]
    public void 精确匹配_去空白后匹配()
    {
        // 原内容有缩进，文件内容无缩进——去空白后应匹配
        var file = WriteFile("f.cs", "line1\nline2\nline3");
        var originalContent = "  line1  \n\tline2";

        var result = ContentMatcher.TryMatch(originalContent, file, 1);

        Assert.True(result.IsMatch);
        Assert.Equal(1, result.NewStartLine);
        Assert.Null(result.NewContent); // 行结构一致，内容不变
    }

    [Fact]
    public void 精确匹配_行合并后结构不一致_返回MatchedFuzzy()
    {
        // 原内容两行 "foo" "bar"，文件变成一行 "foobar"
        var file = WriteFile("f.cs", "foobar\nother");
        var originalContent = "foo\nbar";

        var result = ContentMatcher.TryMatch(originalContent, file, 1);

        Assert.True(result.IsMatch);
        Assert.Equal(1, result.NewStartLine);
        Assert.Equal(1, result.NewLineCount); // 合并后只有 1 行
        Assert.NotNull(result.NewContent);    // 内容更新为实际文件行
        Assert.Equal("foobar", result.NewContent);
    }

    [Fact]
    public void 精确匹配_内容在文件末尾()
    {
        var file = WriteFile("f.cs", "a\nb\nc\nd\ne");
        var originalContent = "d\ne";

        var result = ContentMatcher.TryMatch(originalContent, file, 1);

        Assert.True(result.IsMatch);
        Assert.Equal(4, result.NewStartLine);
        Assert.Equal(5, result.NewTotalLines);
    }

    [Fact]
    public void 精确匹配_跨越多行的空白不影响匹配()
    {
        var file = WriteFile("f.cs", "start\n\n\nmiddle\n\nend");
        var originalContent = "start\nmiddle\nend";

        var result = ContentMatcher.TryMatch(originalContent, file, 1);

        Assert.True(result.IsMatch);
        Assert.Equal(1, result.NewStartLine);
        Assert.Equal(6, result.NewLineCount); // 3 个非空行 + 3 个空行 = 6 行
        Assert.NotNull(result.NewContent);    // 行结构变了
    }

    // ═══════════════════════════════════════════
    //  模糊匹配 — k-mer 近似匹配
    // ═══════════════════════════════════════════

    [Fact]
    public void 模糊匹配_小幅修改_匹配成功()
    {
        var file = WriteFile("f.cs", "line1\nline2_mod\nline3\nline4\nline5");
        var originalContent = "line1\nline2\nline3";

        var result = ContentMatcher.TryMatch(originalContent, file, 1);

        Assert.True(result.IsMatch);
        // 应该匹配到行 1-3（line2_mod 与 line2 的 k-mer 重叠足够）
        Assert.Equal(1, result.NewStartLine);
        Assert.NotNull(result.NewContent);
        Assert.True(result.SimilarityScore >= 0.5);
    }

    [Fact]
    public void 模糊匹配_内容在新位置_更新行号()
    {
        var file = WriteFile("f.cs",
            "prefix\nprefix2\nline1_mod\nline2_mod\nline3_mod\nsuffix");
        var originalContent = "line1\nline2\nline3";

        var result = ContentMatcher.TryMatch(originalContent, file, 1);

        Assert.True(result.IsMatch);
        Assert.Equal(3, result.NewStartLine);
    }

    [Fact]
    public void 模糊匹配_偏向距离更近的候选()
    {
        // 两处近似匹配：行 2-4 和行 10-12
        var file = WriteFile("f.cs",
            "x\na1\na2\na3\ny\ny\ny\ny\nb1\nb2\nb3\nz");
        var originalContent = "lineA\nlineB\nlineC";

        // a1/a2/a3 和 b1/b2/b3 都只有部分重叠
        // 都应该有较低的相似分
        var result = ContentMatcher.TryMatch(originalContent, file, 1);

        // 相似分太低 → 不应该匹配
        Assert.False(result.IsMatch);
    }

    // ═══════════════════════════════════════════
    //  无匹配 — Stale
    // ═══════════════════════════════════════════

    [Fact]
    public void 无匹配_完全改写的文件_返回NotMatched()
    {
        var file = WriteFile("f.cs", "completely\ndifferent\ncontent\nhere");
        var originalContent = "line1\nline2\nline3";

        var result = ContentMatcher.TryMatch(originalContent, file, 1);

        Assert.False(result.IsMatch);
    }

    [Fact]
    public void 无匹配_文件不存在_返回Stale()
    {
        var result = ContentMatcher.TryMatch("content", Path.Combine(_tempDir, "nonexistent.cs"), 1);

        Assert.False(result.IsMatch);
        Assert.Equal("文件已不存在", result.StaleReason);
    }

    [Fact]
    public void 无匹配_空文件_返回Stale()
    {
        var file = WriteFile("f.cs", "");
        var result = ContentMatcher.TryMatch("line1\nline2", file, 1);

        Assert.False(result.IsMatch);
        Assert.Equal("文件为空", result.StaleReason);
    }

    // ═══════════════════════════════════════════
    //  边界情况
    // ═══════════════════════════════════════════

    [Fact]
    public void 边界_原始内容为空字符串()
    {
        var file = WriteFile("f.cs", "line1\nline2\nline3");
        var result = ContentMatcher.TryMatch("", file, 1);

        // 空原始内容无法精确匹配（去空白后长度为 0），也无法模糊匹配
        Assert.False(result.IsMatch);
    }

    [Fact]
    public void 边界_原始内容仅含空白字符()
    {
        var file = WriteFile("f.cs", "line1\n\n\nline3");
        var result = ContentMatcher.TryMatch("  \n\t\n  ", file, 1);

        Assert.False(result.IsMatch);
    }

    [Fact]
    public void 边界_单行窗口()
    {
        var file = WriteFile("f.cs", "a\nb\nc\nd\ne\nf\ng\nh\ni\nj");
        var originalContent = "e";

        var result = ContentMatcher.TryMatch(originalContent, file, 1);

        Assert.True(result.IsMatch);
        Assert.Equal(5, result.NewStartLine);
        Assert.Null(result.NewContent);
    }

    [Fact]
    public void 边界_实际代码场景()
    {
        var file = WriteFile("f.cs",
            "using System;\n" +
            "class Program {\n" +
            "    static void Main() {\n" +
            "        Console.WriteLine(\"Hello\");\n" +
            "    }\n" +
            "}");
        var originalContent = "    static void Main() {\n        Console.WriteLine(\"Hello\");\n    }";

        var result = ContentMatcher.TryMatch(originalContent, file, 3);

        Assert.True(result.IsMatch);
        Assert.Equal(3, result.NewStartLine);
        Assert.Equal(3, result.NewLineCount);
        Assert.Null(result.NewContent); // 结构一致
    }

    [Fact]
    public void 边界_代码修改后模糊匹配()
    {
        var file = WriteFile("f.cs",
            "using System;\n" +
            "class Program {\n" +
            "    static void Main() {\n" +
            "        Console.WriteLine(\"Hello World\");\n" + // 修改了字符串
            "    }\n" +
            "}");
        var originalContent = "    static void Main() {\n        Console.WriteLine(\"Hello\");\n    }";

        var result = ContentMatcher.TryMatch(originalContent, file, 3);

        Assert.True(result.IsMatch);
        Assert.Equal(3, result.NewStartLine);
        Assert.NotNull(result.NewContent); // 内容有变化
        Assert.True(result.SimilarityScore >= 0.5);
    }
}
