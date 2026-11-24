using SSHive.Core.Text;

namespace SSHive.App.Controls;

/// <summary>一行可视行（逻辑行按列宽切出的一段）+ 其所属逻辑行。</summary>
public sealed class CodeRow
{
    public HighlightedLine Line { get; init; } = new();

    public CodeSegment Segment { get; init; } = new(0, 0, 0, true, 0);
}

/// <summary>代码预览的共享排版参数（由 NativeCodeViewer 写入，逐行控件读取）。</summary>
public static class CodeViewStyle
{
    public static string FontFamily { get; set; } = "Cascadia Mono, Consolas";

    public static double FontSize { get; set; } = 13;

    public static double LineHeight { get; set; } = 20;

    public static int CharacterSpacing { get; set; }

    /// <summary>行号列宽度（实测后固定，两种模式共用）。</summary>
    public static double GutterWidth { get; set; } = 52;

    /// <summary>当前字体的单字符宽度（等宽字体按列换行的依据）。</summary>
    public static double CharWidth { get; set; } = 7.8;
}
