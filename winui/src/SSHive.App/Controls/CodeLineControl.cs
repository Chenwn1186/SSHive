using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using SSHive.Core.Text;
using Windows.UI;

namespace SSHive.App.Controls;

/// <summary>
/// 代码视图里的一行（自动换行模式用）：左侧行号 + 右侧可换行的高亮文本。
/// 行号跟着逻辑行走，换行后不会错位。
/// </summary>
public sealed class CodeLineControl : ContentControl
{
    public static readonly DependencyProperty LineProperty = DependencyProperty.Register(
        nameof(Line),
        typeof(HighlightedLine),
        typeof(CodeLineControl),
        new PropertyMetadata(null, OnLineChanged));

    public HighlightedLine? Line
    {
        get => (HighlightedLine?)GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    private static void OnLineChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((CodeLineControl)d).Build();

    private void Build()
    {
        if (Line is null)
        {
            Content = null;
            return;
        }

        var family = new FontFamily(CodeViewStyle.FontFamily);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var number = new TextBlock
        {
            Text = Line.Number.ToString(),
            FontFamily = family,
            FontSize = CodeViewStyle.FontSize,
            LineHeight = CodeViewStyle.LineHeight,
            CharacterSpacing = CodeViewStyle.CharacterSpacing,
            Foreground = DimBrush(),
            TextAlignment = TextAlignment.Right,
            MinWidth = 46,
            Margin = new Thickness(10, 0, 10, 0),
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
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Top,
        };

        var paragraph = new Paragraph { FontFamily = family, FontSize = CodeViewStyle.FontSize };
        foreach (var span in Line.Spans)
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
