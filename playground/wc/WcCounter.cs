using System.Text;

namespace Wc;

/// <summary>文本统计结果：行数、词数、字符数。</summary>
public readonly record struct WcStats(int Lines, int Words, int Characters);

/// <summary>输出选项：控制 Format 输出哪些统计列（按位可组合）。</summary>
[Flags]
public enum WcOptions
{
    None = 0,
    Lines = 1 << 0,
    Words = 1 << 1,
    Characters = 1 << 2,
    All = Lines | Words | Characters,
}

/// <summary>解析后的命令行参数：选项集合与（至多一个）文件参数。</summary>
public sealed record WcArgs(WcOptions Options, string? FileName);

/// <summary>文本统计（wc）核心统计逻辑，纯函数、可单元测试。</summary>
public static class WcCounter
{
    /// <summary>UTF-8 BOM（EF BB BF）解码后对应的字符 U+FEFF。</summary>
    public const char Utf8BomChar = '\uFEFF';

    /// <summary>
    /// 将字节解码为文本：按 BOM 自动识别编码并剥离开头 BOM——
    /// UTF-8 BOM（EF BB BF）按 UTF-8 解码；UTF-16LE BOM（FF FE）/ UTF-16BE BOM（FE FF）
    /// 剥离 BOM 后按对应端序的 UTF-16 解码；无 BOM 时维持原有行为一律按 UTF-8 解码
    /// （ASCII 是其子集，故 ASCII 也走此路径）。
    /// UTF-8 路径非法字节替换为 U+FFFD、不抛异常（原有行为不变）；UTF-16 路径对损坏输入
    /// （孤立代理项、奇数长度截断）抛 DecoderFallbackException（对齐结论：抛异常，走
    /// Program.cs 的 stderr + 退出码 1 分支，不静默替换）。
    /// </summary>
    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 2)
        {
            // UTF-16LE BOM（FF FE）：剥离 BOM 后按 UTF-16LE 解码。
            if (bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                return DecodeUtf16(bytes[2..], bigEndian: false);
            }

            // UTF-16BE BOM（FE FF）：剥离 BOM 后按 UTF-16BE 解码。
            if (bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                return DecodeUtf16(bytes[2..], bigEndian: true);
            }
        }

        var span = bytes;
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
        {
            span = span[3..];
        }

        // 无 BOM（含 ASCII）：一律按 UTF-8 解码（对齐结论：UTF-16 仅靠 BOM 识别，
        // 「无 BOM 的 UTF-16 默认按 UTF-16LE 处理」只约束 UTF-16 判定成立后的端序回退）。
        var encoding = new UTF8Encoding(
            encoderShouldEmitUTF8Identifier: false,
            throwOnInvalidBytes: false);
        return encoding.GetString(span);
    }

    /// <summary>
    /// 按指定端序解码 UTF-16 负载（调用方已剥离 BOM）。损坏输入（孤立代理项、奇数长度
    /// 截断）抛 DecoderFallbackException，不静默替换。
    /// </summary>
    private static string DecodeUtf16(ReadOnlySpan<byte> bytes, bool bigEndian)
    {
        var encoding = new UnicodeEncoding(
            bigEndian: bigEndian,
            byteOrderMark: false,
            throwOnInvalidBytes: true);
        return encoding.GetString(bytes);
    }

    /// <summary>
    /// 统计文本的行数、词数、字符数。统计前剥离开头的 UTF-8 BOM 字符（U+FEFF），
    /// 保证 BOM 不计入字符数与词数。
    /// </summary>
    public static WcStats Count(string text)
    {
        var content = text.Length > 0 && text[0] == Utf8BomChar ? text[1..] : text;
        return new WcStats(CountLines(content), CountWords(content), CountCharacters(content));
    }

    /// <summary>
    /// 行数：GNU wc 语义，统计 '\n' 换行符个数；CRLF 按 1 个 '\n' 计；
    /// 末尾无换行的最后一行不计入。
    /// </summary>
    public static int CountLines(string content)
    {
        var count = 0;
        foreach (var c in content)
        {
            if (c == '\n')
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// 词数：按所有 Unicode 空白（char.IsWhiteSpace）切分，丢弃空 token。
    /// 等价于把文本切分为「非空白字符的最长连续段」。
    /// </summary>
    public static int CountWords(string content)
    {
        var count = 0;
        var inWord = false;
        foreach (var c in content)
        {
            if (char.IsWhiteSpace(c))
            {
                inWord = false;
            }
            else if (!inWord)
            {
                count++;
                inWord = true;
            }
        }

        return count;
    }

    /// <summary>
    /// 字符数：Unicode 码点数口径，含全部换行符；BMP 外字符（emoji、'𠀀' 等）计 1。
    /// </summary>
    public static int CountCharacters(string content) => content.EnumerateRunes().Count();

    /// <summary>
    /// 解析命令行参数（GNU getopt permute 语义）：以 '-' 开头且长度 &gt; 1 的参数视为选项，
    /// 其余视为文件参数，二者允许混排（wc file.txt -l ≡ wc -l file.txt）；
    /// 选项支持分开（-l -w）与合并（-lw ≡ -l -w，合并内部顺序无关即 -wl ≡ -lw）写法，
    /// 重复选项按集合去重、不报错。未知选项或多余文件参数（&gt; 1 个）抛 ArgumentException。
    /// </summary>
    public static WcArgs Parse(string[] args)
    {
        WcOptions options = WcOptions.None;
        string? fileName = null;

        foreach (var arg in args)
        {
            if (arg.Length > 1 && arg[0] == '-')
            {
                foreach (var c in arg[1..])
                {
                    options |= c switch
                    {
                        'l' => WcOptions.Lines,
                        'w' => WcOptions.Words,
                        'c' => WcOptions.Characters,
                        _ => throw new ArgumentException($"wc: 未知选项 '-{c}'"),
                    };
                }
            }
            else
            {
                if (fileName is not null)
                {
                    throw new ArgumentException("用法: wc [选项] [文件名]");
                }

                fileName = arg;
            }
        }

        return new WcArgs(options, fileName);
    }

    /// <summary>
    /// 生成输出行：无选项（或三列全选）时格式「行数 词数 字符数 文件名」；
    /// 带选项时仅输出选中列（按 l、w、c 固定顺序）、单空格分隔，末尾接文件名。
    /// 数字不做列宽对齐；无文件名（stdin 输入）时以 "-" 占位。
    /// </summary>
    public static string Format(WcStats stats, string? fileName, WcOptions options = WcOptions.All)
    {
        if (options == WcOptions.None)
        {
            options = WcOptions.All; // 无选项等价于三列全选
        }

        var columns = new List<string>(4);
        if (options.HasFlag(WcOptions.Lines))
        {
            columns.Add(stats.Lines.ToString());
        }

        if (options.HasFlag(WcOptions.Words))
        {
            columns.Add(stats.Words.ToString());
        }

        if (options.HasFlag(WcOptions.Characters))
        {
            columns.Add(stats.Characters.ToString());
        }

        columns.Add(fileName ?? "-");
        return string.Join(' ', columns);
    }
}