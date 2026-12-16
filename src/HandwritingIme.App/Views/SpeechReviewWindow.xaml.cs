using System.Windows;

namespace HandwritingIme.App.Views;

/// <summary>语音结果的手动修改窗口（候选模式，「编辑…」按钮）。</summary>
public partial class SpeechReviewWindow : Window
{
    public SpeechReviewWindow(string text)
    {
        InitializeComponent();
        Editor.Text = text ?? string.Empty;
        Editor.SelectAll();
        Editor.Focus();
    }

    /// <summary>用户确认后的文本；取消时保持为空。</summary>
    public string ResultText { get; private set; } = string.Empty;

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        ResultText = Editor.Text?.Trim() ?? string.Empty;
        DialogResult = true;
    }
}
