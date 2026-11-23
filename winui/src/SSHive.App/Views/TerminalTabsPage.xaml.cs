using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SSHive.Core.Logging;

namespace SSHive.App.Views;

/// <summary>
/// P0.5 终端宿主自检页：不连 SSH，只验证"WebView2 + xterm.js"这条链路。
/// 键盘输入直接本地回显，因此可以单独确认输入、输入法、滚轮、粘贴、焦点。
/// P3 会用真正的 SSH 会话页替换它。
/// </summary>
public sealed partial class TerminalTabsPage : UserControl
{
    private readonly StringBuilder _line = new();
    private bool _initialized;

    public TerminalTabsPage()
    {
        InitializeComponent();

        Terminal.Input += OnInput;
        Terminal.PageLoaded += OnPageLoaded;
        Terminal.ErrorReceived += (_, message) => HintText.Text = message;
        Terminal.Diagnostics += (_, message) => HintText.Text = message;
        Terminal.Resized += (_, size) => HintText.Text = $"PTY 尺寸 {size.Columns}×{size.Rows}";
        Terminal.Ack += (_, ack) => HintText.Text = $"JS 已确认 {ack.Chunks} 批 / {ack.Total} 字节";
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        try
        {
            await Terminal.EnsureInitializedAsync();
        }
        catch (Exception ex)
        {
            HintText.Text = $"终端宿主初始化失败：{ex.Message}";
            LogBus.Instance.Error("Terminal", $"终端宿主初始化失败：{ex}");
        }
    }

    public void BringTerminalFocus() => Terminal.FocusTerminal();

    private void OnPageLoaded(object? sender, EventArgs e)
    {
        Terminal.WriteText(
            "\u001b[1;36mSSHive 终端宿主自检\u001b[0m\r\n" +
            "1) 直接敲键盘：字符应立刻回显\r\n" +
            "2) 中文：切输入法输入，候选框应跟随光标（先在上面输入框打中文再点这里）\r\n" +
            "3) 滚轮：一格应滚动一行；TUI 里滚轮交给应用\r\n" +
            "4) Ctrl+Shift+C 复制选区；工具条「粘贴」插入剪贴板内容\r\n" +
            "5) 点「诊断」查看 cols/rows/渲染器与已确认字节数\r\n" +
            "\r\n$ ");
        // 首帧时窗口可能还没完成激活，焦点会被首个可聚焦控件（输入框）抢走；
        // 稍后再要一次，保证"启动即可打字"。
        Terminal.FocusTerminal();
        DispatcherQueue.TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () => Terminal.FocusTerminal());
    }

    private void OnInput(object? sender, string data)
    {
        Terminal.WriteText(data);
        _line.Append(data);

        if (!data.Contains('\r'))
        {
            return;
        }

        var command = _line.ToString().TrimEnd('\r', '\n');
        _line.Clear();
        Terminal.WriteText($"\r\n\u001b[32mecho\u001b[0m: {command}\r\n$ ");
    }

    private void OnWriteSampleClick(object sender, RoutedEventArgs e)
    {
        Terminal.WriteText(
            "\u001b[33m— 示例输出 —\u001b[0m\r\n" +
            "普通文本 normal text\r\n" +
            "\u001b[31m红色\u001b[0m \u001b[32m绿色\u001b[0m \u001b[34m蓝色\u001b[0m\r\n" +
            "宽字符：中文测试 日本語 한국어 😀🚀\r\n" +
            "制表：\tA\tB\tC\r\n" +
            "$ ");
    }

    private void OnWriteBulkClick(object sender, RoutedEventArgs e)
    {
        var builder = new StringBuilder();
        for (var i = 1; i <= 500; i++)
        {
            builder.Append($"\u001b[90m{i,4}\u001b[0m  line {i} 中文内容 {i * 7}\r\n");
        }

        Terminal.WriteText(builder.ToString());
        Terminal.SendCommand("scrollBottom");
    }

    private async void OnPasteClick(object sender, RoutedEventArgs e) => await Terminal.PasteFromClipboardAsync();

    private void OnFocusClick(object sender, RoutedEventArgs e) => Terminal.FocusTerminal();

    private void OnDiagClick(object sender, RoutedEventArgs e) => Terminal.SendCommand("diag");
}
