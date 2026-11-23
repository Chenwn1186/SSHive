using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using SSHive.App.Controls;
using SSHive.Core.Text;

namespace SSHive.App.Views.Preview;

/// <summary>
/// 原生代码视图（TextMateSharp 高亮）。
/// 不换行：行号列 + 单块 RichTextBlock；换行：逐行控件（行号在每行开头，换行不错位）。
/// 两种模式都用系统文本栈，ClearType 清晰。
/// </summary>
public sealed partial class NativeCodeViewer : UserControl
{
    private List<HighlightedLine>? _lines;
    private Paragraph? _paragraph;
    private bool _wrap;

    public NativeCodeViewer()
    {
        InitializeComponent();
    }

    public void ApplySettings(string fontFamily, double fontSize, double lineHeight, int characterSpacing, bool wordWrap)
    {
        CodeViewStyle.FontFamily = fontFamily;
        CodeViewStyle.FontSize = fontSize;
        CodeViewStyle.LineHeight = lineHeight;
        CodeViewStyle.CharacterSpacing = characterSpacing;

        var family = new FontFamily(fontFamily);

        Gutter.FontFamily = family;
        Gutter.FontSize = fontSize;
        Gutter.LineHeight = lineHeight;
        Gutter.CharacterSpacing = characterSpacing;

        CodeHost.FontFamily = family;
        CodeHost.FontSize = fontSize;
        CodeHost.LineHeight = lineHeight;
        CodeHost.CharacterSpacing = characterSpacing;

        if (_paragraph is not null)
        {
            _paragraph.FontFamily = family;
            _paragraph.FontSize = fontSize;
        }

        var modeChanged = _wrap != wordWrap;
        _wrap = wordWrap;

        Scroll.Visibility = wordWrap ? Visibility.Collapsed : Visibility.Visible;
        WrapLines.Visibility = wordWrap ? Visibility.Visible : Visibility.Collapsed;

        if (wordWrap && modeChanged && _lines is not null)
        {
            RefreshWrapLines();
        }
    }

    public void SetContent(IReadOnlyList<HighlightedLine> lines)
    {
        _lines = lines.ToList();

        Gutter.Text = string.Join('\n', _lines.Select(l => l.Number.ToString()));

        var paragraph = new Paragraph
        {
            FontFamily = CodeHost.FontFamily,
            FontSize = CodeHost.FontSize,
        };
        _paragraph = paragraph;

        for (var i = 0; i < _lines.Count; i++)
        {
            foreach (var span in _lines[i].Spans)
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

            if (i < _lines.Count - 1)
            {
                paragraph.Inlines.Add(new LineBreak());
            }
        }

        CodeHost.Blocks.Clear();
        CodeHost.Blocks.Add(paragraph);

        if (_wrap)
        {
            RefreshWrapLines();
        }

        Scroll.ChangeView(0, 0, null, disableAnimation: true);
    }

    private void RefreshWrapLines()
    {
        var lines = _lines;
        WrapLines.ItemsSource = null;
        WrapLines.ItemsSource = lines;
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
}
