using System.Text;
using Wc;
using Xunit;

namespace Wc.Tests;

public class WcCounterTests
{
    [Fact]
    public void EmptyContent_AllZero()
    {
        var stats = WcCounter.Count("");
        Assert.Equal(0, stats.Lines);
        Assert.Equal(0, stats.Words);
        Assert.Equal(0, stats.Characters);
    }

    [Fact]
    public void LastLineWithoutNewline_IsNotCounted()
    {
        // "a\nb"：仅 1 个 '\n'，末尾无换行的 "b" 不计入行数。
        var stats = WcCounter.Count("a\nb");
        Assert.Equal(1, stats.Lines);
        Assert.Equal(2, stats.Words);
        Assert.Equal(3, stats.Characters);
    }

    [Fact]
    public void TrailingNewline_CountsEveryLine()
    {
        var stats = WcCounter.Count("a\nb\n");
        Assert.Equal(2, stats.Lines);
    }

    [Fact]
    public void Crlf_CountsAsSingleNewline()
    {
        // "\r\n" 只统计其中的 '\n'。
        var stats = WcCounter.Count("a\r\nb\r\n");
        Assert.Equal(2, stats.Lines);
        Assert.Equal(6, stats.Characters); // a \r \n b \r \n
    }

    [Fact]
    public void Newlines_AreIncludedInCharacterCount()
    {
        var stats = WcCounter.Count("a\n");
        Assert.Equal(2, stats.Characters); // 'a' + '\n'
    }

    [Fact]
    public void SplitsOnUnicodeWhitespace_AndDiscardsEmptyTokens()
    {
        // 空格、制表符、换行、全角空格(U+3000) 均为分隔符，连续空白丢弃空 token。
        var stats = WcCounter.Count("foo\u3000bar\tbaz\n\n   qux");
        Assert.Equal(4, stats.Words);
    }

    [Fact]
    public void WhitespaceOnly_ZeroWords()
    {
        var stats = WcCounter.Count(" \t\r\n\u3000 ");
        Assert.Equal(0, stats.Words);
    }

    [Fact]
    public void LeadingBomChar_IsNotCountedInCharsOrWords()
    {
        var stats = WcCounter.Count("\uFEFFhello");
        Assert.Equal(5, stats.Characters);
        Assert.Equal(1, stats.Words);
        Assert.Equal(0, stats.Lines);
    }

    [Fact]
    public void NonBmpCharacters_CountAsOneEach()
    {
        // 😀 (U+1F600) 与 𠀀 (U+20000) 均为 BMP 外字符，按码点数计 1。
        var stats = WcCounter.Count("\U0001F600\U00020000");
        Assert.Equal(2, stats.Characters);
        Assert.Equal(1, stats.Words);
    }

    [Fact]
    public void MixedBmpAndNonBmp_CountedByCodePoint()
    {
        var stats = WcCounter.Count("a\U0001F600b");
        Assert.Equal(3, stats.Characters);
    }

    [Fact]
    public void Decode_StripsUtf8Bom()
    {
        byte[] bytes = { 0xEF, 0xBB, 0xBF, (byte)'x' };
        var text = WcCounter.Decode(bytes);
        Assert.Equal("x", text);
    }

    [Fact]
    public void Decode_NoBom_DecodesAsUtf8()
    {
        byte[] bytes = { (byte)'x', (byte)'y', (byte)'z' };
        var text = WcCounter.Decode(bytes);
        Assert.Equal("xyz", text);
    }

    [Fact]
    public void Decode_InvalidBytes_ReplacedWithUfffd_NoThrow()
    {
        byte[] bytes = { (byte)'a', 0xFF, (byte)'b' };
        var text = WcCounter.Decode(bytes);
        Assert.Contains('\uFFFD', text);

        var stats = WcCounter.Count(text);
        Assert.True(stats.Characters >= 3);
    }

    [Fact]
    public void EndToEnd_BomDecodeThenCount()
    {
        // EF BB BF + "hi\n😀"：剥离 BOM 后统计。
        byte[] bytes =
        {
            0xEF, 0xBB, 0xBF,
            (byte)'h', (byte)'i', (byte)'\n',
            0xF0, 0x9F, 0x98, 0x80, // 😀 (U+1F600)
        };
        var text = WcCounter.Decode(bytes);
        Assert.Equal("hi\n\U0001F600", text);

        var stats = WcCounter.Count(text);
        Assert.Equal(1, stats.Lines);
        Assert.Equal(2, stats.Words);
        Assert.Equal(4, stats.Characters); // h i \n 😀
    }

    // ---- UTF-16 解码 Decode（UTF-16LE/BE，含 BOM） ----

    [Fact]
    public void Decode_Utf16LeBom_DecodesAsUtf16Le()
    {
        // FF FE + "hi\n😀"（UTF-16LE）：剥离 BOM 后解码，BMP 外字符正常还原。
        var bytes = WithUtf16LeBom("hi\n\U0001F600");
        Assert.Equal("hi\n\U0001F600", WcCounter.Decode(bytes));
    }

    [Fact]
    public void Decode_Utf16BeBom_DecodesAsUtf16Be()
    {
        // FE FF + "héllo\n😀"（UTF-16BE）：剥离 BOM 后按大端解码。
        var bytes = WithUtf16BeBom("héllo\n\U0001F600");
        Assert.Equal("héllo\n\U0001F600", WcCounter.Decode(bytes));
    }

    [Fact]
    public void Decode_Utf16LeBom_ThenCount()
    {
        // "hello world\n"：解码后统计与 UTF-8 路径结果一致。
        var text = WcCounter.Decode(WithUtf16LeBom("hello world\n"));
        var stats = WcCounter.Count(text);
        Assert.Equal(1, stats.Lines);
        Assert.Equal(2, stats.Words);
        Assert.Equal(12, stats.Characters); // h e l l o ␣ w o r l d \n
    }

    [Fact]
    public void Decode_Utf16BeBom_NonBmp_ThenCount()
    {
        // "hi\n😀"：UTF-16BE 解码后按码点统计（😀 计 1）。
        var stats = WcCounter.Count(WcCounter.Decode(WithUtf16BeBom("hi\n\U0001F600")));
        Assert.Equal(1, stats.Lines);
        Assert.Equal(2, stats.Words);
        Assert.Equal(4, stats.Characters); // h i \n 😀
    }

    [Fact]
    public void Decode_Utf16LeBom_Crlf_CountsAsSingleNewline()
    {
        // "\r\n" 在 UTF-16 解码后仍只统计其中的 '\n'。
        var stats = WcCounter.Count(WcCounter.Decode(WithUtf16LeBom("a\r\nb\r\n")));
        Assert.Equal(2, stats.Lines);
        Assert.Equal(6, stats.Characters); // a \r \n b \r \n
    }

    [Fact]
    public void Decode_Utf16Bom_EmptyPayload_ReturnsEmptyString()
    {
        Assert.Equal("", WcCounter.Decode(new byte[] { 0xFF, 0xFE }));
        Assert.Equal("", WcCounter.Decode(new byte[] { 0xFE, 0xFF }));
    }

    [Fact]
    public void Decode_Utf16BytesWithoutBom_NotTreatedAsUtf16()
    {
        // 对齐结论（策略 a）：UTF-16 仅靠 BOM 识别；无 BOM 一律按 UTF-8 解码，
        // 「无 BOM 的 UTF-16 默认按 UTF-16LE 处理」只约束 UTF-16 判定成立后的端序回退。
        // 无 BOM 的 UTF-16LE 字节流（61 00 62 00 = "ab"）不会被当作 UTF-16 解码。
        var utf16LeNoBom = Encoding.Unicode.GetBytes("ab");
        var text = WcCounter.Decode(utf16LeNoBom);
        Assert.NotEqual("ab", text);
        Assert.Contains('\0', text); // 0x61='a'、0x00 按 UTF-8 解码为 NUL
    }

    [Fact]
    public void Decode_Utf16Le_OddLength_Throws()
    {
        // 奇数长度截断（3 字节负载）：UTF-16 路径抛异常，不静默替换（对齐结论 2）。
        var bytes = new byte[] { 0xFF, 0xFE, (byte)'a', 0x00, 0x01 };
        Assert.Throws<DecoderFallbackException>(() => WcCounter.Decode(bytes));
    }

    [Fact]
    public void Decode_Utf16Le_LoneSurrogate_Throws()
    {
        // 孤立高代理项 D800（LE：00 D8）后未跟低代理项：抛异常。
        var bytes = new byte[] { 0xFF, 0xFE, 0x00, 0xD8, (byte)'x', 0x00 };
        Assert.Throws<DecoderFallbackException>(() => WcCounter.Decode(bytes));
    }

    [Fact]
    public void Decode_Utf16Be_LoneSurrogate_Throws()
    {
        // 孤立低代理项 DC00（BE：DC 00）前无高代理项：抛异常。
        var bytes = new byte[] { 0xFE, 0xFF, 0xDC, 0x00, 0x00, (byte)'x' };
        Assert.Throws<DecoderFallbackException>(() => WcCounter.Decode(bytes));
    }

    [Fact]
    public void Format_WithFileName_ProducesFourColumnLine()
    {
        var stats = new WcStats(2, 3, 4);
        Assert.Equal("2 3 4 sample.txt", WcCounter.Format(stats, "sample.txt"));
    }

    [Fact]
    public void Format_StdinWithoutFileName_UsesDashPlaceholder()
    {
        // 对齐结论：stdin 输入输出用 "-" 占位文件名。
        var stats = new WcStats(1, 1, 5);
        Assert.Equal("1 1 5 -", WcCounter.Format(stats, null));
    }

    // ---- 选项输出 Format ----

    [Fact]
    public void Format_LineOption_OutputsOnlyLineCount_PlusFileName()
    {
        var stats = new WcStats(2, 3, 4);
        Assert.Equal("2 sample.txt", WcCounter.Format(stats, "sample.txt", WcOptions.Lines));
    }

    [Fact]
    public void Format_WordOption_OutputsOnlyWordCount_PlusFileName()
    {
        var stats = new WcStats(2, 3, 4);
        Assert.Equal("3 sample.txt", WcCounter.Format(stats, "sample.txt", WcOptions.Words));
    }

    [Fact]
    public void Format_CharOption_OutputsOnlyCharCount_PlusFileName()
    {
        var stats = new WcStats(2, 3, 4);
        Assert.Equal("4 sample.txt", WcCounter.Format(stats, "sample.txt", WcOptions.Characters));
    }

    [Fact]
    public void Format_LineOption_StdinWithoutFileName_UsesDashPlaceholder()
    {
        // 对齐结论：stdin 场景 wc -l 输出 "3 -"，不输出裸数字。
        var stats = new WcStats(2, 3, 4);
        Assert.Equal("2 -", WcCounter.Format(stats, null, WcOptions.Lines));
    }

    [Fact]
    public void Format_CombinedOptions_OutputsSelectedColumnsInLwcOrder()
    {
        // 按 l、w、c 固定顺序、单空格分隔，仅输出选中列加文件名。
        var stats = new WcStats(2, 3, 4);
        Assert.Equal("2 3 sample.txt", WcCounter.Format(stats, "sample.txt", WcOptions.Lines | WcOptions.Words));
        Assert.Equal("3 4 sample.txt", WcCounter.Format(stats, "sample.txt", WcOptions.Words | WcOptions.Characters));
        Assert.Equal("2 4 sample.txt", WcCounter.Format(stats, "sample.txt", WcOptions.Lines | WcOptions.Characters));
    }

    [Fact]
    public void Format_AllThreeOptions_EqualsNoOptionOutput()
    {
        // 对齐结论：三选全（-lcw）等价于无选项的三列输出。
        var stats = new WcStats(2, 3, 4);
        Assert.Equal("2 3 4 sample.txt", WcCounter.Format(stats, "sample.txt", WcOptions.All));
        Assert.Equal(
            WcCounter.Format(stats, "sample.txt"),
            WcCounter.Format(stats, "sample.txt", WcOptions.All));
    }

    [Fact]
    public void Format_NoOptions_DefaultsToAllThreeColumns()
    {
        // 无选项（None）等价于三列全选，维持原输出格式。
        var stats = new WcStats(2, 3, 4);
        Assert.Equal("2 3 4 sample.txt", WcCounter.Format(stats, "sample.txt", WcOptions.None));
    }

    // ---- 参数解析 Parse ----

    [Fact]
    public void Parse_NoArgs_NoOptions_NoFile()
    {
        var result = WcCounter.Parse(Array.Empty<string>());
        Assert.Equal(WcOptions.None, result.Options);
        Assert.Null(result.FileName);
    }

    [Fact]
    public void Parse_SeparateOptions_AndFile()
    {
        var result = WcCounter.Parse(new[] { "-l", "-w", "-c", "a.txt" });
        Assert.Equal(WcOptions.All, result.Options);
        Assert.Equal("a.txt", result.FileName);
    }

    [Fact]
    public void Parse_MergedOptions_EquivalentToSeparate_OrderIrrelevant()
    {
        // -lw ≡ -l -w；合并写法内部顺序无关（-wl ≡ -lw）；-lcw ≡ 三选全。
        Assert.Equal(WcOptions.Lines | WcOptions.Words, WcCounter.Parse(new[] { "-lw" }).Options);
        Assert.Equal(WcOptions.Lines | WcOptions.Words, WcCounter.Parse(new[] { "-wl" }).Options);
        Assert.Equal(WcOptions.All, WcCounter.Parse(new[] { "-lcw" }).Options);
    }

    [Fact]
    public void Parse_OptionsAfterFileName_Allowed()
    {
        // wc file.txt -l ≡ wc -l file.txt（GNU getopt permute 语义）。
        var result = WcCounter.Parse(new[] { "a.txt", "-l" });
        Assert.Equal(WcOptions.Lines, result.Options);
        Assert.Equal("a.txt", result.FileName);
    }

    [Fact]
    public void Parse_RepeatedOptions_Deduplicated()
    {
        var result = WcCounter.Parse(new[] { "-l", "-l", "a.txt" });
        Assert.Equal(WcOptions.Lines, result.Options);
        Assert.Equal("a.txt", result.FileName);
    }

    [Fact]
    public void Parse_OptionsOnly_NoFile_ReadsStdin()
    {
        var result = WcCounter.Parse(new[] { "-w" });
        Assert.Equal(WcOptions.Words, result.Options);
        Assert.Null(result.FileName);
    }

    [Fact]
    public void Parse_UnknownOption_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() => WcCounter.Parse(new[] { "-x" }));
        Assert.Contains("未知选项", ex.Message);
        Assert.Contains("-x", ex.Message);
    }

    [Fact]
    public void Parse_UnknownOptionInsideMerged_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() => WcCounter.Parse(new[] { "-lx" }));
        Assert.Contains("未知选项", ex.Message);
        Assert.Contains("-x", ex.Message);
    }

    [Fact]
    public void Parse_MultipleFiles_Throws()
    {
        // 维持单文件契约：多余文件参数 → stderr 用法错误 + 退出码 1。
        var ex = Assert.Throws<ArgumentException>(() => WcCounter.Parse(new[] { "-l", "a.txt", "b.txt" }));
        Assert.Contains("用法", ex.Message);
    }

    [Fact]
    public void Parse_InterleavedSecondFile_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() => WcCounter.Parse(new[] { "a.txt", "-w", "b.txt" }));
        Assert.Contains("用法", ex.Message);
    }

    // ---- 测试辅助：构造带 BOM 的 UTF-16 字节流 ----

    private static byte[] WithUtf16LeBom(string text)
    {
        var payload = Encoding.Unicode.GetBytes(text); // UTF-16LE
        var bytes = new byte[2 + payload.Length];
        bytes[0] = 0xFF;
        bytes[1] = 0xFE;
        payload.CopyTo(bytes, 2);
        return bytes;
    }

    private static byte[] WithUtf16BeBom(string text)
    {
        var payload = Encoding.BigEndianUnicode.GetBytes(text); // UTF-16BE
        var bytes = new byte[2 + payload.Length];
        bytes[0] = 0xFE;
        bytes[1] = 0xFF;
        payload.CopyTo(bytes, 2);
        return bytes;
    }
}