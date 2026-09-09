using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Helpers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Orange.Ams.UI.Rendering;

/// <summary>
/// Markdown → Avalonia 单控件渲染器（grill/markdown-render 实现 S8，IQ7 方案 A）。
/// 整条 markdown 渲染为**单个** <see cref="SelectableTextBlock"/>，样式全部走 Inlines（Run/Span）。
/// 单 TextLayout 承载全部文本 → **原生跨行/跨段/整条选择直接可用**，无需控制器/捕获竞争/Ctrl+C 拦截。
/// 解析职责交给 Markdig（完整 CommonMark + PipeTables 扩展）。
///
/// 视觉退化（用户接受）：代码块整块矩形背景、引用左边条、表格网格线退化为文字级样式
/// （等宽字体/Run 背景/语言前缀/行分隔符均保留）。
/// </summary>
public static class MarkdownRenderer
{
    private static readonly MarkdownPipeline Pipeline =
        new MarkdownPipelineBuilder().UsePipeTables().Build();

    // ── token 化静态资源（色值/字号一律出自 Theme.axaml 资源字典） ──
    private static readonly FontFamily MonospaceFont = FontFamily.Parse("Consolas, Courier New, monospace");
    private static readonly IBrush? LinkForeground = GetBrush("BrandSecondaryBrush");
    private static readonly IBrush? MutedForeground = GetBrush("TextMutedBrush");
    private static readonly IBrush? SecondaryForeground = GetBrush("TextSecondaryBrush");
    private static readonly IBrush? InlineCodeBackground = GetBrush("SurfaceCardAltBrush");
    private static readonly IBrush? CodeBlockBackground = GetBrush("SurfaceCodeBrush");
    private static readonly double? FontSizeSmall = GetDouble("FontSizeSmall");
    private static readonly double? FontSizeNormal = GetDouble("FontSizeNormal");
    private static readonly double? FontSizeSection = GetDouble("FontSizeSectionHeader");

    /// <summary>
    /// 渲染整条 Markdown 为单个可选中的文本块（空/白串返回空文本块）。
    /// <paramref name="compact"/> 为 true 时（思考内容场景）整体采用暗色（TextSecondary）+ 小一号（FontSizeSmall）。
    /// </summary>
    public static Control Render(string? markdown, bool compact = false)
    {
        var tb = new SelectableTextBlock
        {
            Classes = { "md-body" },
            TextWrapping = TextWrapping.Wrap,
        };

        if (string.IsNullOrWhiteSpace(markdown))
            return tb;

        var doc = Markdig.Markdown.Parse(markdown, Pipeline);
        var style = compact
            ? new RunStyle(Foreground: SecondaryForeground, FontSize: FontSizeSmall ?? 11)
            : new RunStyle();
        foreach (var block in doc)
            RenderBlock(block, tb, style);

        // 尾部多余换行裁剪
        if (tb.Inlines is { Count: > 0 })
            TrimTrailingLineBreaks(tb);
        return tb;
    }

    private static void RenderBlock(Block block, SelectableTextBlock tb, RunStyle style)
    {
        switch (block)
        {
            case HeadingBlock heading:
                RenderHeading(heading, tb, style);
                break;
            case ParagraphBlock paragraph:
                AppendInlines(paragraph.Inline, tb, style);
                AddRun(tb, "\n", style);
                break;
            case FencedCodeBlock fenced:
                RenderCodeBlock(fenced.Lines, fenced.Info, tb, style);
                break;
            case CodeBlock code:
                RenderCodeBlock(code.Lines, null, tb, style);
                break;
            case ListBlock list:
                RenderList(list, tb, style);
                break;
            case QuoteBlock quote:
                RenderQuote(quote, tb, style);
                break;
            case Markdig.Extensions.Tables.Table table:
                RenderTable(table, tb, style);
                break;
            case ThematicBreakBlock:
                AddRun(tb, "────────────────────", style.WithForeground(MutedForeground));
                AddRun(tb, "\n", style);
                break;
            default:
                break; // HTML 块/未识别块：忽略
        }
    }

    private static void RenderHeading(HeadingBlock heading, SelectableTextBlock tb, RunStyle style)
    {
        // 标题字号相对基准缩放：compact（思考）下随基准小一号
        var baseSize = style.FontSize ?? FontSizeNormal ?? 13;
        var size = heading.Level switch
        {
            1 => baseSize * 1.6,
            2 => baseSize * 1.4,
            3 => baseSize * 1.2,
            _ => baseSize,
        };
        var headingStyle = style.WithFontSize(size).WithWeight(FontWeight.Bold);
        AppendInlines(heading.Inline, tb, headingStyle);
        AddRun(tb, "\n", style);
    }

    private static void RenderCodeBlock(StringLineGroup lines, string? lang, SelectableTextBlock tb, RunStyle style)
    {
        if (!string.IsNullOrWhiteSpace(lang))
        {
            var langStyle = style
                .WithFontSize(FontSizeSmall ?? 11)
                .WithForeground(MutedForeground)
                .WithFamily(MonospaceFont);
            AddRun(tb, lang.Trim() + "\n", langStyle);
        }

        var codeStyle = style
            .WithFamily(MonospaceFont)
            .WithFontSize(FontSizeSmall ?? 11)
            .WithBackground(CodeBlockBackground);
        if (lines.Lines is { } codeLines)
            foreach (var line in codeLines.Take(lines.Count))
                AddRun(tb, line.ToString() + "\n", codeStyle);
        AddRun(tb, "\n", style);
    }

    private static void RenderList(ListBlock list, SelectableTextBlock tb, RunStyle style)
    {
        var index = int.TryParse(list.OrderedStart, out var start) ? start : 1;
        foreach (var child in list)
        {
            if (child is not ListItemBlock item)
                continue;

            var marker = list.IsOrdered ? $"{index}." : "•";
            index++;
            var markerStyle = style.WithWeight(FontWeight.Bold).WithForeground(SecondaryForeground);
            AddRun(tb, marker + " ", markerStyle);

            foreach (var itemBlock in item)
                RenderBlock(itemBlock, tb, style);
        }
    }

    private static void RenderQuote(QuoteBlock quote, SelectableTextBlock tb, RunStyle style)
    {
        // 单控件退化：引用 = 竖线前缀 + 内容（左边条无法表达，保留可见性）
        var quoteStyle = style.WithForeground(SecondaryForeground);
        foreach (var child in quote)
        {
            AddRun(tb, "▍ ", quoteStyle.WithForeground(LinkForeground));
            RenderBlock(child, tb, quoteStyle);
        }
    }

    private static void RenderTable(Markdig.Extensions.Tables.Table table, SelectableTextBlock tb, RunStyle style)
    {
        // 单控件退化：表格 = 每行 " | " 分隔 + 表头加粗（网格线无法表达）
        var r = 0;
        foreach (var row in table)
        {
            if (row is not TableRow tr)
                continue;
            var isHeader = r == 0;
            var cellStyle = isHeader
                ? style.WithWeight(FontWeight.Bold)
                : style;

            var cells = new List<string>();
            foreach (var cell in tr)
            {
                if (cell is not TableCell tc)
                    continue;
                var text = ExtractCellText(tc);
                cells.Add(text);
            }
            AddRun(tb, string.Join(" | ", cells), cellStyle);
            AddRun(tb, "\n", style);
            r++;
        }
        AddRun(tb, "\n", style);
    }

    private static string ExtractCellText(TableCell cell)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var block in cell)
        {
            if (block is ParagraphBlock p)
                AppendPlainInlines(p.Inline, sb);
        }
        return sb.ToString();
    }

    // ═══════════════════════════════════════════════════════════
    //  行内渲染（TextBlock.Inlines 收集 Run）
    // ═══════════════════════════════════════════════════════════

    /// <summary>行内样式上下文（Run 属性叠加，随 Emphasis/Code/Link 嵌套传播）。</summary>
    private sealed record RunStyle(
        FontWeight? Weight = null,
        FontStyle? Style = null,
        IBrush? Foreground = null,
        TextDecorationCollection? Decorations = null,
        FontFamily? Family = null,
        IBrush? Background = null,
        double? FontSize = null)
    {
        public RunStyle WithWeight(FontWeight w) => this with { Weight = w };
        public RunStyle WithStyle(FontStyle s) => this with { Style = s };
        public RunStyle WithForeground(IBrush? f) => this with { Foreground = f };
        public RunStyle WithDecorations(TextDecorationCollection? d) => this with { Decorations = d };
        public RunStyle WithFamily(FontFamily fam) => this with { Family = fam };
        public RunStyle WithBackground(IBrush? bg) => this with { Background = bg };
        public RunStyle WithFontSize(double size) => this with { FontSize = size };
    }

    private static void AppendInlines(ContainerInline? container, SelectableTextBlock tb, RunStyle? style = null)
    {
        if (container is null)
            return;
        style ??= new RunStyle();

        foreach (var inline in container)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    AddRun(tb, literal.Content.ToString(), style);
                    break;

                case LineBreakInline:
                    AddRun(tb, "\n", style);
                    break;

                case CodeInline code:
                {
                    var codeStyle = style
                        .WithFamily(MonospaceFont)
                        .WithBackground(InlineCodeBackground)
                        .WithForeground(SecondaryForeground);
                    AddRun(tb, code.Content.ToString(), codeStyle);
                    break;
                }

                case EmphasisInline emph:
                {
                    var childStyle = style;
                    if (emph.DelimiterChar != '~')
                    {
                        if (emph.DelimiterCount >= 2)
                            childStyle = childStyle.WithWeight(FontWeight.Bold);
                        if (emph.DelimiterCount == 1)
                            childStyle = childStyle.WithStyle(FontStyle.Italic);
                    }
                    AppendInlines(emph, tb, childStyle);
                    break;
                }

                case LinkInline link:
                    if (link.IsImage)
                    {
                        // 图片降级：渲染原始语法文本（不加载、不崩溃），可框选复制
                        var alt = link.FirstChild?.ToString() ?? string.Empty;
                        AddRun(tb, $"![{alt}]({link.Url ?? string.Empty})", style);
                    }
                    else
                    {
                        var linkStyle = style
                            .WithForeground(LinkForeground)
                            .WithDecorations(TextDecorations.Underline);
                        if (link.FirstChild is not null)
                            AppendInlines(link, tb, linkStyle);
                        else
                            AddRun(tb, link.Url ?? string.Empty, linkStyle);
                    }
                    break;

                case AutolinkInline auto:
                    AddRun(tb, auto.Url ?? auto.ToString(),
                        style.WithForeground(LinkForeground).WithDecorations(TextDecorations.Underline));
                    break;

                case ContainerInline containerInline:
                    AppendInlines(containerInline, tb, style);
                    break;

                default:
                    break;
            }
        }
    }

    private static void AddRun(SelectableTextBlock tb, string text, RunStyle style)
    {
        if (text.Length == 0)
            return;
        tb.Inlines ??= new InlineCollection();
        var run = new Run { Text = text };
        if (style.Weight is { } weight)
            run.FontWeight = weight;
        if (style.Style is { } fontStyle)
            run.FontStyle = fontStyle;
        if (style.Foreground is { } foreground)
            run.Foreground = foreground;
        if (style.Decorations is { } decorations)
            run.TextDecorations = decorations;
        if (style.Family is { } family)
            run.FontFamily = family;
        if (style.Background is { } background)
            run.Background = background;
        if (style.FontSize is { } fontSize)
            run.FontSize = fontSize;
        tb.Inlines.Add(run);
    }

    private static void AppendPlainInlines(ContainerInline? container, System.Text.StringBuilder sb)
    {
        if (container is null)
            return;
        foreach (var inline in container)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    sb.Append(literal.Content.ToString());
                    break;
                case LineBreakInline:
                    sb.Append('\n');
                    break;
                case CodeInline code:
                    sb.Append(code.Content.ToString());
                    break;
                case EmphasisInline emph:
                    AppendPlainInlines(emph, sb);
                    break;
                case LinkInline link:
                    AppendPlainInlines(link, sb);
                    break;
                case ContainerInline containerInline:
                    AppendPlainInlines(containerInline, sb);
                    break;
            }
        }
    }

    private static void TrimTrailingLineBreaks(SelectableTextBlock tb)
    {
        if (tb.Inlines is not { Count: > 0 } inlines)
            return;
        var last = inlines[^1];
        if (last is Run { Text: "\n" or "\n\n" })
            inlines.Remove(last);
    }

    private static IBrush? GetBrush(string key)
        => Application.Current?.Resources.TryGetResource(key, null, out var value) == true && value is IBrush brush
            ? brush
            : null;

    private static double? GetDouble(string key)
        => Application.Current?.Resources.TryGetResource(key, null, out var value) == true && value is double d
            ? d
            : null;
}
