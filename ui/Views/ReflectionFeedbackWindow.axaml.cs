using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Orange.Ams.UI.Views;

/// <summary>
/// 反思反馈窗口——用户发起反思前收集反馈：
/// ① 主要问题/反馈（帮助反思者确定本次反思聚焦的主要问题）；
/// ② skill 生成/优化指示（要求反思者生成或优化 skill）。
/// 两字段均可空（用户反馈仅为提示）；"确定并反思"返回结果，"取消"/关闭窗口返回 null。
/// </summary>
public partial class ReflectionFeedbackWindow : Window
{
    private readonly TaskCompletionSource<ReflectionFeedbackResult?> _tcs = new();

    public ReflectionFeedbackWindow()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 模态展示并等待用户反馈。返回 null 表示用户取消（不发起反思）。
    /// </summary>
    public static Task<ReflectionFeedbackResult?> ShowAsync(Window owner)
    {
        var window = new ReflectionFeedbackWindow { Owner = owner };
        var task = window._tcs.Task;
        window.ShowDialog(owner);
        return task;
    }

    /// <summary>点击"确定并反思"：收集两字段返回结果。</summary>
    private void OkButton_Click(object? sender, RoutedEventArgs e)
    {
        _tcs.TrySetResult(new ReflectionFeedbackResult(
            QuestionBox.Text?.Trim() ?? "",
            SkillBox.Text?.Trim() ?? ""));
        Close();
    }

    /// <summary>点击"取消"：返回 null（不发起反思、无副作用）。</summary>
    private void CancelButton_Click(object? sender, RoutedEventArgs e)
    {
        _tcs.TrySetResult(null);
        Close();
    }

    /// <summary>窗口被关闭（X 按钮）视为取消。</summary>
    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _tcs.TrySetResult(null);
    }
}
