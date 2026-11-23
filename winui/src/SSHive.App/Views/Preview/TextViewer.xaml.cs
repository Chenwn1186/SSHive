using Microsoft.UI.Xaml.Controls;

namespace SSHive.App.Views.Preview;

/// <summary>
/// 只读文本预览：ScrollViewer + TextBlock（不用 TextBox——TextBox 在 Grid 里会被压成一行，
/// 这是之前"只能看到第一行"的根因）。等宽字体、不折行、可选中复制。
/// </summary>
public sealed partial class TextViewer : UserControl
{
    public TextViewer()
    {
        InitializeComponent();
    }

    public void SetText(string text)
    {
        Body.Text = text;
        Scroll.ChangeView(0, 0, null, disableAnimation: true);
    }

    public string Text => Body.Text;
}
