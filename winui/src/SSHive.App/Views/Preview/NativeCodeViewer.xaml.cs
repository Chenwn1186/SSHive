using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SSHive.App.Controls;
using SSHive.Core.Text;

namespace SSHive.App.Views.Preview;

/// <summary>
/// 原生代码视图（TextMateSharp 高亮）。
/// 换行断点按等宽列宽预先算好（VS Code simple 策略），XAML 里每行都是 NoWrap 的一段文本，
/// 因此不会出现 RichTextBlock 参与换行测量导致的布局抖动与性能问题；只虚拟化可视行。
/// </summary>
public sealed partial class NativeCodeViewer : UserControl
{
    private List<HighlightedLine>? _lines;
    private List<CodeRow> _rows = new();
    private double _lastWidth = -1;
    private int _wrapColumns = -1;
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
        _wrap = wordWrap;

        CodeViewStyle.CharWidth = MeasureCharWidth();

        UpdateScrollMode();
        if (_lines is not null)
        {
            RebuildRows(force: true);
        }
    }

    public void SetContent(IReadOnlyList<HighlightedLine> lines)
    {
        _lines = lines.ToList();
        CodeViewStyle.CharWidth = MeasureCharWidth();
        CodeViewStyle.GutterWidth = MeasureGutterWidth(_lines);
        UpdateScrollMode();
        RebuildRows(force: true);
    }

    private void OnLinesSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || Math.Abs(e.NewSize.Width - _lastWidth) < 4)
        {
            return;
        }

        _lastWidth = e.NewSize.Width;
        RebuildRows(force: false);
    }

    private void UpdateScrollMode()
    {
        ScrollViewer.SetVerticalScrollMode(Lines, ScrollMode.Enabled);
        ScrollViewer.SetHorizontalScrollMode(Lines, _wrap ? ScrollMode.Disabled : ScrollMode.Enabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(
            Lines,
            _wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
    }

    private void RebuildRows(bool force)
    {
        if (_lines is null || _lines.Count == 0)
        {
            return;
        }

        var availableWidth = GetViewportWidth();
        var columns = availableWidth > 0 && CodeViewStyle.CharWidth > 0
            ? Math.Max(8, (int)(availableWidth / CodeViewStyle.CharWidth))
            : 0;

        if (!force && columns == _wrapColumns)
        {
            return;
        }

        _wrapColumns = columns;

        var segments = MonospaceWrap.Compute(_lines, _wrap ? columns : 0);
        var rows = new List<CodeRow>(segments.Count);
        foreach (var segment in segments)
        {
            rows.Add(new CodeRow { Line = _lines[segment.LineIndex], Segment = segment });
        }

        // 保留滚动位置：换行开关/宽度变化只换数据，不重建可视区之外的东西
        var scroll = FindScrollViewer(Lines);
        var offset = scroll?.VerticalOffset ?? 0;

        _rows = rows;
        Lines.ItemsSource = rows;

        if (scroll is not null && offset > 0)
        {
            DispatcherQueue.TryEnqueue(() => scroll.ChangeView(null, offset, null, disableAnimation: true));
        }
    }

    private double GetViewportWidth()
    {
        var scroll = FindScrollViewer(Lines);
        if (scroll is not null && scroll.ViewportWidth > 0)
        {
            return scroll.ViewportWidth - Lines.Padding.Left - Lines.Padding.Right;
        }

        return Math.Max(0, Lines.ActualWidth - Lines.Padding.Left - Lines.Padding.Right);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer)
            {
                return viewer;
            }

            var nested = FindScrollViewer(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static double MeasureCharWidth()
    {
        var probe = new TextBlock
        {
            Text = new string('0', 64),
            FontFamily = new FontFamily(CodeViewStyle.FontFamily),
            FontSize = CodeViewStyle.FontSize,
            CharacterSpacing = CodeViewStyle.CharacterSpacing,
        };
        probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = probe.DesiredSize.Width / 64.0;
        return width > 0 ? width : CodeViewStyle.FontSize * 0.6;
    }

    private static double MeasureGutterWidth(IReadOnlyList<HighlightedLine> lines)
    {
        var digits = Math.Max(1, lines.Count.ToString().Length);
        var probe = new TextBlock
        {
            Text = new string('0', digits),
            FontFamily = new FontFamily(CodeViewStyle.FontFamily),
            FontSize = CodeViewStyle.FontSize,
        };
        probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width + 14 + 10 + 2;
    }
}
