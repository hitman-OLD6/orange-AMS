using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

using ClosedXML.Excel;

using CsvHelper;

using UglyToad.PdfPig;

namespace Orange.Ams.Tools.BuiltIn;

/// <summary>
/// 附件处理工具集，静态类。提供压缩包解压、PDF 文本提取、电子表格（xlsx/csv）读取能力。
/// 不持有状态，所有路径从 ToolCallContext.Agent.Config.WorkspaceRoot 解析。
/// 工具内异常捕获返回 <see cref="ToolResult"/> 错误（同 BasicTools 模式）。
/// 移植自原项目 AttachmentToolService。
/// </summary>
[ToolPackage("attachment")]
public static class AttachmentTools
{
    private const int MaxPdfTextLength = 50000;
    private const int MaxSpreadsheetRows = 500;
    private const int MaxSpreadsheetTextLength = 50000;

    /// <summary>解压压缩包到 workspace 内指定目录。支持 zip / tar / tar.gz。</summary>
    [ToolFunction("解压压缩包到工作区指定目录。支持 zip、tar、tar.gz。返回解压目录与文件数。")]
    public static object ExtractArchive(
        [ToolParameter("压缩包路径（相对 workspace 根目录）")] string filePath,
        [ToolParameter("目标解压目录（相对 workspace 根目录）")] string destDir,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var src = ResolvePath(workspaceRoot, filePath);
            var dest = ResolvePath(workspaceRoot, destDir);

            RequireInsideWorkspace(workspaceRoot, src, filePath);
            RequireInsideWorkspace(workspaceRoot, dest, destDir);

            if (!File.Exists(src))
                return ToolResult.Error(context.ToolCallId, $"压缩包不存在: {filePath}");

            Directory.CreateDirectory(dest);

            var lower = src.ToLowerInvariant();
            if (lower.EndsWith(".zip"))
            {
                ZipFile.ExtractToDirectory(src, dest, overwriteFiles: true);
            }
            else if (lower.EndsWith(".tar"))
            {
                TarFile.ExtractToDirectory(src, dest, overwriteFiles: true);
            }
            else if (lower.EndsWith(".tar.gz") || lower.EndsWith(".tgz"))
            {
                using var fs = File.OpenRead(src);
                using var gz = new GZipStream(fs, CompressionMode.Decompress);
                TarFile.ExtractToDirectory(gz, dest, overwriteFiles: true);
            }
            else
            {
                return ToolResult.Error(context.ToolCallId, $"不支持的压缩格式: {Path.GetExtension(src)}（仅支持 zip/tar/tar.gz）");
            }

            var fileCount = Directory.GetFiles(dest, "*", SearchOption.AllDirectories).Length;
            return new { success = true, destDir, fileCount };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"解压失败: {ex.Message}");
        }
    }

    /// <summary>提取 PDF 文件全文文本（逐页 GetText 拼接，截断 50000 字符）。</summary>
    [ToolFunction("提取 PDF 文件全文文本。逐页提取，截断到 50000 字符。")]
    public static object ReadPdf(
        [ToolParameter("PDF 文件路径（相对 workspace 根目录）")] string filePath,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var src = ResolvePath(workspaceRoot, filePath);

            if (!File.Exists(src))
                return ToolResult.Error(context.ToolCallId, $"文件不存在: {filePath}");

            var sb = new StringBuilder();
            var pageCount = 0;
            using var doc = PdfDocument.Open(src);
            foreach (var page in doc.GetPages())
            {
                pageCount++;
                var text = page.Text;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    sb.AppendLine($"--- 第 {page.Number} 页 ---");
                    sb.AppendLine(text.Trim());

                    if (sb.Length > MaxPdfTextLength)
                    {
                        sb.Length = MaxPdfTextLength;
                        sb.AppendLine("\n[... 内容已截断 ...]");
                        break;
                    }
                }
            }

            var content = sb.Length == 0
                ? "PDF 文件无文本内容（可能是扫描件）。"
                : sb.ToString();

            return new { success = true, content, pages = pageCount };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"读取 PDF 失败: {ex.Message}");
        }
    }

    /// <summary>读取电子表格（.xlsx 用 ClosedXML，.csv 用 CsvHelper）为行字典 JSON。</summary>
    [ToolFunction("读取电子表格内容（支持 .xlsx 与 .csv）。返回表头与行数据 JSON，截断到 500 行/50000 字符。")]
    public static object ReadSpreadsheet(
        [ToolParameter("电子表格文件路径（相对 workspace 根目录）")] string filePath,
        ToolCallContext context = null!)
    {
        try
        {
            var workspaceRoot = context.Agent.Config!.WorkspaceRoot;
            var src = ResolvePath(workspaceRoot, filePath);

            if (!File.Exists(src))
                return ToolResult.Error(context.ToolCallId, $"文件不存在: {filePath}");

            var ext = Path.GetExtension(src).ToLowerInvariant();
            var rows = new List<Dictionary<string, object?>>();
            string[]? headers = null;

            if (ext == ".xlsx" || ext == ".xlsm")
            {
                using var workbook = new XLWorkbook(src);
                var worksheet = workbook.Worksheets.First();
                var lastRow = worksheet.LastRowUsed();
                var lastCol = worksheet.LastColumnUsed();

                if (lastRow == null || lastCol == null)
                    return new { success = true, headers = Array.Empty<string>(), rowCount = 0, content = "电子表格为空。" };

                // 读取表头
                headers = new string[lastCol.ColumnNumber()];
                for (var c = 1; c <= lastCol.ColumnNumber(); c++)
                    headers[c - 1] = worksheet.Cell(1, c).GetString();

                // 读取数据行
                for (var r = 2; r <= lastRow.RowNumber() && rows.Count < MaxSpreadsheetRows; r++)
                {
                    var row = new Dictionary<string, object?>();
                    for (var c = 1; c <= headers.Length; c++)
                    {
                        var cell = worksheet.Cell(r, c);
                        row[headers[c - 1]] = cell.DataType == XLDataType.Number
                            ? (object?)cell.GetValue<double>()
                            : cell.GetString();
                    }
                    rows.Add(row);
                }
            }
            else if (ext == ".csv")
            {
                using var reader = new StreamReader(src, Encoding.UTF8);
                using var csv = new CsvReader(reader, CultureInfo.InvariantCulture);

                while (csv.Read() && rows.Count < MaxSpreadsheetRows)
                {
                    var row = new Dictionary<string, object?>();
                    for (var i = 0; i < csv.Parser.Count; i++)
                    {
                        var header = i < csv.HeaderRecord?.Length ? csv.HeaderRecord![i] : $"Column{i}";
                        row[header] = csv.GetField(i);
                    }
                    rows.Add(row);
                }
                headers = csv.HeaderRecord;
            }
            else
            {
                return ToolResult.Error(context.ToolCallId, $"不支持的电子表格格式: {ext}（仅支持 .xlsx/.csv）");
            }

            var jsonOptions = new JsonSerializerOptions
            {
                WriteIndented = false,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            };
            var json = JsonSerializer.Serialize(rows, jsonOptions);

            var truncated = false;
            if (json.Length > MaxSpreadsheetTextLength)
            {
                json = json[..MaxSpreadsheetTextLength] + "\n[... 内容已截断 ...]";
                truncated = true;
            }

            var headerInfo = headers is not null ? string.Join(", ", headers) : "";
            var content = $"表头: {headerInfo}\n共 {rows.Count} 行数据。\n{json}";

            return new { success = true, headers = headerInfo, rowCount = rows.Count, content, truncated };
        }
        catch (Exception ex)
        {
            return ToolResult.Error(context.ToolCallId, $"读取电子表格失败: {ex.Message}");
        }
    }

    /// <summary>路径解析：绝对路径原样返回，相对路径拼接到 workspaceRoot。</summary>
    private static string ResolvePath(string workspaceRoot, string path)
    {
        if (Path.IsPathRooted(path))
            return Path.GetFullPath(path);
        return Path.GetFullPath(Path.Combine(workspaceRoot, path));
    }

    /// <summary>
    /// 校验 resolvedPath 位于 workspaceRoot 内，否则抛 UnauthorizedAccessException
    /// （与 BasicTools.RequireInsideWorkspace 同一模式，路径边界裁定 2026-08-09：写操作限工作区内）。
    /// </summary>
    private static void RequireInsideWorkspace(string workspaceRoot, string resolvedPath, string originalPath)
    {
        var normalized = Path.GetFullPath(resolvedPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetFullPath(workspaceRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (!normalized.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(normalized, root, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException(
                $"安全限制: 解压操作仅允许在 Workspace 内执行。请求路径: {originalPath}");
        }
    }
}
