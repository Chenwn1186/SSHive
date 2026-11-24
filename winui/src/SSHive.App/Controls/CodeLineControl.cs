using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using SSHive.Core.Text;
using Windows.UI;

namespace SSHive.App.Controls;

/// <summary>
/// 代码视图里的一行：左侧行号 + 右侧高亮文本。
/// 换行只改这一行的 TextWrapping/宽度，列表本身不重建（对齐 VS Code 的做法：只重排可视行）。
/// </summary>
public sealed class CodeLineControl : ContentControl
{
    public static readonly DependencyProperty LineProperty = DependencyProperty.Register(
        nameof(Line),
        typeof(HighlightedLine),
        typeof(CodeLineControl),
        new PropertyMetadata(null, OnLineChanged));

    private RichTextBlock? _block;
    private TextBlock? _number;

    public HighlightedLine? Line
    {
        get => (HighlightedLine?)GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    public CodeLineControl()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Top;
        HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    private static void OnLineChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((CodeLineControl)d).Build();

    /// <summary>布局参数变化或换行开关切换时调用：只更新本行，不重建列表。</summary>
    public void ApplyMode()
    {
        var family = new FontFamily(CodeViewStyle.FontFamily);
        if (_number is not null)
        {
            _number.FontFamily = family;
            _number.FontSize = CodeViewStyle.FontSize;
            _number.LineHeight = CodeViewStyle.LineHeight;
            _number.CharacterSpacing = CodeViewStyle.CharacterSpacing;
            _number.Width = CodeViewStyle.GutterWidth;
        }

        if (_block is not null)
        {
            _block.FontFamily = family;
            _block.FontSize = CodeViewStyle.FontSize;
            _block.LineHeight = CodeViewStyle.LineHeight;
            _block.CharacterSpacing = CodeViewStyle.CharacterSpacing;
            _block.TextWrapping = CodeViewStyle.Wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        }

        Width = CodeViewStyle.Wrap && CodeViewStyle.ViewportWidth > 0
            ? Math.Max(120, CodeViewStyle.ViewportWidth)
            : double.NaN;
    }

    private void Build()
    {
        if (Line is null)
        {
            Content = null;
            return;
        }

        var family = new FontFamily(CodeViewStyle.FontFamily);
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _number = new TextBlock
        {
            Text = Line.Number.ToString(),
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
        Grid.SetColumn(_number, 0);
        grid.Children.Add(_number);

        _block = new RichTextBlock
        {
            FontFamily = family,
            FontSize = CodeViewStyle.FontSize,
            LineHeight = CodeViewStyle.LineHeight,
            CharacterSpacing = CodeViewStyle.CharacterSpacing,
            IsTextSelectionEnabled = true,
            TextWrapping = CodeViewStyle.Wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextAlignment = TextAlignment.Left,
            HorizontalAlignment = HorizontalAlignment.Stretch,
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

        _block.Blocks.Add(paragraph);
        Grid.SetColumn(_block, 1);
        grid.Children.Add(_block);

        Content = grid;
        ApplyMode();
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
