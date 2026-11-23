using Microsoft.UI.Text;
using SSHive.Core.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace SSHive.App.Views.Preview;

/// <summary>
/// 原生代码视图：RichTextBlock + 行号（TextMateSharp 高亮）。
/// 用系统文本栈渲染，所以和界面其它文字一样清晰（WebView 的灰度抗锯齿会显得发糊）。
/// </summary>
public sealed partial class NativeCodeViewer : UserControl
{
    private Paragraph? _paragraph;

    public NativeCodeViewer()
    {
        InitializeComponent();
    }

    public void ApplySettings(string fontFamily, double fontSize, double lineHeight, int characterSpacing, bool wordWrap)
    {
        var family = new FontFamily(fontFamily);
        CodeHost.FontFamily = family;
        CodeHost.FontSize = fontSize;
        CodeHost.LineHeight = lineHeight;
        CodeHost.CharacterSpacing = characterSpacing;
        CodeHost.TextWrapping = wordWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;

        Gutter.FontFamily = family;
        Gutter.FontSize = fontSize;
        Gutter.LineHeight = lineHeight;
        Gutter.CharacterSpacing = characterSpacing;
        // 自动换行时物理行与逻辑行不再一一对应，行号会错位，直接隐藏
        Gutter.Visibility = wordWrap ? Visibility.Collapsed : Visibility.Visible;

        Scroll.HorizontalScrollBarVisibility = wordWrap
            ? ScrollBarVisibility.Disabled
            : ScrollBarVisibility.Auto;

        if (_paragraph is not null)
        {
            _paragraph.FontFamily = family;
            _paragraph.FontSize = fontSize;
        }
    }

    private static Windows.UI.Color ParseColor(string value)
    {
        var hex = value.TrimStart('#');
        if (hex.Length < 6)
        {
            return Windows.UI.Color.FromArgb(255, 200, 200, 200);
        }

        return Windows.UI.Color.FromArgb(
            255,
            Convert.ToByte(hex[..2], 16),
            Convert.ToByte(hex[2..4], 16),
            Convert.ToByte(hex[4..6], 16));
    }

    public void SetContent(IReadOnlyList<HighlightedLine> lines)
    {
        Gutter.Text = string.Join('\n', Enumerable.Range(1, Math.Max(1, lines.Count)).Select(i => i.ToString()));

        var paragraph = new Paragraph
        {
            FontFamily = CodeHost.FontFamily,
            FontSize = CodeHost.FontSize,
        };
        _paragraph = paragraph;
        for (var i = 0; i < lines.Count; i++)
        {
            foreach (var span in lines[i].Spans)
            {
                var run = new Run { Text = span.Text };
                if (span.Foreground is { Length: > 0 } hex)
                {
                    run.Foreground = new SolidColorBrush(ParseColor(hex));
                }

                if (span.Bold)
                {
                    run.FontWeight = FontWeights.SemiBold;
                }

                if (span.Italic)
                {
                    run.FontStyle = Windows.UI.Text.FontStyle.Italic;
                }

                paragraph.Inlines.Add(run);
            }

            if (i < lines.Count - 1)
            {
                paragraph.Inlines.Add(new LineBreak());
            }
        }

        CodeHost.Blocks.Clear();
        CodeHost.Blocks.Add(paragraph);
        Scroll.ChangeView(0, 0, null, disableAnimation: true);
    }
}
