#if false
// ═══════════════════════════════════════════════════════════════════════════
// 已废弃（grill/markdown-render IQ7 方案 A，2026-08-11）：
// 原用于"条目级空白拖拽路由 + 跨块连续选中"的多块模拟选择方案。
// 该方案在实现后破坏原生选择——卡片级 PointerMoved 抢 Pointer.Capture，
// 原生 SelectableTextBlock 依赖 Captured==自身 更新选区，捕获被抢全灭。
// 方案 A 改为单 SelectableTextBlock 承载整条 markdown，原生跨行/跨段选择
// 直接可用，无需本类。保留代码供追溯，不参与编译。
// ═══════════════════════════════════════════════════════════════════════════

using Avalonia;
using Avalonia.Controls;

namespace Orange.Ams.UI.Rendering;

/// <summary>扩展可选中文本块（已废弃，见文件头说明）。</summary>
public class SelectableTextBlockEx : SelectableTextBlock
{
    public int GetTextPosition(Point point)
    {
        var layout = CreateTextLayout(Text);
        var p = point - new Point(Padding.Left, Padding.Top);
        return layout.HitTestPoint(p).TextPosition;
    }
}
#endif
