namespace SSHive.App.Controls;

/// <summary>代码预览的共享排版参数（由 NativeCodeViewer 写入，逐行控件读取）。</summary>
public static class CodeViewStyle
{
    public static string FontFamily { get; set; } = "Cascadia Mono, Consolas";

    public static double FontSize { get; set; } = 13;

    public static double LineHeight { get; set; } = 20;

    public static int CharacterSpacing { get; set; }

    /// <summary>行号列宽度：由布局实测回填，两种模式共用，切换时文本不横向跳动。</summary>
    public static double GutterWidth { get; set; } = 52;

    /// <summary>是否自动换行。切换时只改已实现行的 TextWrapping/宽度，不重建列表。</summary>
    public static bool Wrap { get; set; }

    /// <summary>当前视口宽度（换行模式下行宽上限）。</summary>
    public static double ViewportWidth { get; set; }
}
