using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using SSHive.Core.Text;
using Windows.UI;

namespace SSHive.App.Controls;

/// <summary>
/// 一行可视行：行号（仅逻辑行首显示）+ 已按列切好的 NoWrap 高亮文本。
/// 换行断点在外面算好，这里不做任何 TextWrapping 测量——避免 RichTextBlock 参与换行布局。
/// </summary>
public sealed class CodeLineControl : ContentControl
{
    public static readonly DependencyProperty RowProperty = DependencyProperty.Register(
        nameof(Row),
        typeof(CodeRow),
        typeof(CodeLineControl),
        new PropertyMetadata(null, OnRowChanged));

    public CodeRow? Row
    {
        get => (CodeRow?)GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    public CodeLineControl()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Top;
        HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    private static void OnRowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((CodeLineControl)d).Build();

    private void Build()
    {
        if (Row is not { } row)
        {
            Content = null;
            return;
        }

        var family = new FontFamily(CodeViewStyle.FontFamily);
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var number = new TextBlock
        {
            Text = row.Segment.IsFirst ? row.Line.Number.ToString() : string.Empty,
            FontFamily = family,
            FontSize = CodeViewStyle.FontSize,
            LineHeight = CodeViewStyle.LineHeight,
            CharacterSpacing = CodeViewStyle.CharacterSpacing,
            Foreground = DimBrush(),
            TextAlignment = TextAlignment.Right,
            Width = CodeViewStyle.GutterWidth,
            Padding = new Thickness(14, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Top,
            IsTextSelectionEnabled = false,
        };
        Grid.SetColumn(number, 0);
        grid.Children.Add(number);

        var block = new RichTextBlock
        {
            FontFamily = family,
            FontSize = CodeViewStyle.FontSize,
            LineHeight = CodeViewStyle.LineHeight,
            CharacterSpacing = CodeViewStyle.CharacterSpacing,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.NoWrap,
            TextAlignment = TextAlignment.Left,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(row.Segment.IndentColumns * CodeViewStyle.CharWidth, 0, 0, 0),
        };

        var paragraph = new Paragraph { FontFamily = family, FontSize = CodeViewStyle.FontSize };
        var start = row.Segment.Start;
        var end = start + row.Segment.Length;
        var offset = 0;

        foreach (var span in row.Line.Spans)
        {
            var spanStart = offset;
            var spanEnd = offset + span.Text.Length;
            offset = spanEnd;

            var from = Math.Max(start, spanStart);
            var to = Math.Min(end, spanEnd);
            if (from >= to)
            {
                continue;
            }

            var run = new Run
            {
                Text = span.Text.Substring(from - spanStart, to - from),
            };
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

        if (paragraph.Inlines.Count == 0)
        {
            paragraph.Inlines.Add(new Run { Text = " " });
        }

        block.Blocks.Add(paragraph);
        Grid.SetColumn(block, 1);
        grid.Children.Add(block);

        Content = grid;
    }

    private static Brush DimBrush() =>
        Application.Current.Resources.TryGetValue("TextFillColorTertiaryBrush", out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(Color.FromArgb(255, 140, 140, 140));

    private static Color ParseColor(string value)
    {
        var hex = value.TrimStart('#');
        if (hex.Length < 6)
        {
            return Color.FromArgb(255, 200, 200, 200);
        }

        return Color.FromArgb(
            255,
            Convert.ToByte(hex[..2], 16),
            Convert.ToByte(hex[2..4], 16),
            Convert.ToByte(hex[4..6], 16));
    }
}
