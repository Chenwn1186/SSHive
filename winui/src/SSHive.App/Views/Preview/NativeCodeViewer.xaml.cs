using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SSHive.App.Controls;
using SSHive.Core.Text;

namespace SSHive.App.Views.Preview;

/// <summary>
/// 原生代码视图（TextMateSharp 高亮）：始终是逐行虚拟化列表（ListView）。
/// 自动换行开关只改已实现行的 TextWrapping/宽度，不重建列表，也不重置滚动位置——
/// 与 VS Code 的"只重排可视行"一致。
/// </summary>
public sealed partial class NativeCodeViewer : UserControl
{
    private List<HighlightedLine>? _lines;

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
        CodeViewStyle.Wrap = wordWrap;

        UpdateViewportWidth();
        UpdateScrollMode();
        UpdateLineModes();
    }

    public void SetContent(IReadOnlyList<HighlightedLine> lines)
    {
        _lines = lines.ToList();
        CodeViewStyle.GutterWidth = MeasureGutterWidth(_lines);
        Lines.ItemsSource = _lines;
        UpdateViewportWidth();
        UpdateScrollMode();
        UpdateLineModes();
    }

    private void OnLinesSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateViewportWidth();
        UpdateLineModes();
    }

    private void UpdateViewportWidth()
    {
        var width = Lines.ActualWidth - Lines.Padding.Left - Lines.Padding.Right - 14;
        if (width > 0)
        {
            CodeViewStyle.ViewportWidth = width;
        }
    }

    private void UpdateScrollMode()
    {
        ScrollViewer.SetVerticalScrollMode(Lines, ScrollMode.Enabled);
        ScrollViewer.SetHorizontalScrollMode(
            Lines,
            CodeViewStyle.Wrap ? ScrollMode.Disabled : ScrollMode.Enabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(
            Lines,
            CodeViewStyle.Wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
    }

    private void UpdateLineModes()
    {
        if (Lines.ItemsPanelRoot is not { } panel)
        {
            return;
        }

        foreach (var child in panel.Children)
        {
            if (child is ListViewItem { Content: CodeLineControl line })
            {
                line.ApplyMode();
            }
        }
    }

    private static double MeasureGutterWidth(IReadOnlyList<HighlightedLine> lines)
    {
        var digits = Math.Max(1, lines.Count.ToString().Length);
        var probe = new TextBlock
        {
            Text = new string('0', digits),
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(CodeViewStyle.FontFamily),
            FontSize = CodeViewStyle.FontSize,
        };
        probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width + 14 + 10 + 2;
    }
}
