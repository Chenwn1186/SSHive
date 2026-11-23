namespace SSHive.App.Controls;

/// <summary>代码预览的共享排版参数（由 NativeCodeViewer 写入，逐行控件读取）。</summary>
public static class CodeViewStyle
{
    public static string FontFamily { get; set; } = "Cascadia Mono, Consolas";

    public static double FontSize { get; set; } = 13;

    public static double LineHeight { get; set; } = 20;

    public static int CharacterSpacing { get; set; }
}
