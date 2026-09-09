#if false
// ═══════════════════════════════════════════════════════════════════════════
// 已废弃（grill/markdown-render IQ7 方案 A，2026-08-11）：
// 原为"空白拖拽选中 + 跨块连续选中"的条目级选择控制器（统一文本流 + 延迟启动
// + Ctrl+C 隧道）。实现后破坏原生选择（抢 Pointer.Capture），已被 IQ7 方案 A
// 的单 SelectableTextBlock 渲染取代。保留代码供追溯，不参与编译。
// ═══════════════════════════════════════════════════════════════════════════

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;

using Orange.Ams.UI.ViewModels;

namespace Orange.Ams.UI.Rendering;

public sealed class ChatItemSelectionController
{
    public static ChatItemSelectionController? Active { get; private set; }
    private const double DragThreshold = 4.0;

    private readonly Border _card;
    private readonly List<SelectableTextBlockEx> _blocks = new();
    private readonly List<(SelectableTextBlockEx Block, int FlowStart, int FlowEnd)> _segments = new();

    private bool _pressed;
    private bool _selecting;
    private Point _pressPoint;
    private int _flowStart = -1;
    private int _flowEnd = -1;

    public bool IsSelecting => _selecting;

    private ChatItemSelectionController(Border card) => _card = card;

    public static ChatItemSelectionController Get(Border card)
        => card.Tag as ChatItemSelectionController ?? Attach(card);

    private static ChatItemSelectionController Attach(Border card)
    {
        var c = new ChatItemSelectionController(card);
        card.Tag = c;
        return c;
    }

    public void OnPointerPressed(PointerPressedEventArgs e) { }
    public void OnPointerMoved(PointerEventArgs e) { }
    public void OnPointerReleased(PointerReleasedEventArgs e) { }
}
#endif
