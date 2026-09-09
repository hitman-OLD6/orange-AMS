using System.Text;
using Wc;

Console.OutputEncoding = Encoding.UTF8;

// 参数契约：支持 -l/-w/-c 选项（可分开或合并写法，如 -lw，允许与文件参数混排），
// 仅支持 0 或 1 个文件参数。
WcArgs parsed;
try
{
    parsed = WcCounter.Parse(args);
}
catch (ArgumentException ex)
{
    // 未知选项 / 多余文件参数：写 stderr、退出码 1，不输出统计行。
    Console.Error.WriteLine(ex.Message);
    return 1;
}

try
{
    byte[] bytes;
    var fileName = parsed.FileName;

    if (fileName is null)
    {
        // 无文件参数：从标准输入读取原始字节（UTF-16 支持同样适用于 stdin，
        // 与文件参数共用同一 Decode 路径）。
        bytes = ReadStandardInput();
    }
    else
    {
        bytes = File.ReadAllBytes(fileName);
    }

    var text = WcCounter.Decode(bytes);
    var stats = WcCounter.Count(text);

    // 输出：无选项时为「行数 词数 字符数 文件名」，数字间单空格分隔、不做宽度对齐；
    // 带选项时仅输出选中列（l、w、c 固定顺序）加文件名；stdin 输入无文件名，按对齐结论以 "-" 占位。
    Console.WriteLine(WcCounter.Format(stats, fileName, parsed.Options));

    return 0;
}
catch (Exception ex)
{
    // 文件打开失败（不存在 / 无权限 / 路径为目录）或输入解码失败（如损坏的 UTF-16
    // 输入：孤立代理项、奇数长度截断）：写 stderr、退出码 1，不输出统计行。
    Console.Error.WriteLine($"wc: {ex.Message}");
    return 1;
}

static byte[] ReadStandardInput()
{
    using var input = Console.OpenStandardInput();
    using var buffer = new MemoryStream();
    input.CopyTo(buffer);
    return buffer.ToArray();
}