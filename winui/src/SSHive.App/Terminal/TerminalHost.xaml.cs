using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using SSHive.App.Services;
using SSHive.Core.Logging;
using Windows.ApplicationModel.DataTransfer;

namespace SSHive.App.Terminal;

/// <summary>
/// 一个 xterm.js 终端宿主（WebView2）。只负责"渲染 + 桥"，不含 SSH 逻辑：
/// <list type="bullet">
/// <item>远端字节 → <see cref="Write"/>（攒批 8ms/8KB，单批 ≤32KB，base64 过桥）；</item>
/// <item>键盘输入 → <see cref="Input"/> 事件；尺寸变化 → <see cref="Resized"/> 事件；</item>
/// <item>复制/粘贴/外链/响铃/标题 → 对应事件或直接处理。</item>
/// </list>
/// </summary>
public sealed partial class TerminalHost : UserControl
{
    private const int FlushIntervalMs = 8;
    private const int FlushThresholdBytes = 8 * 1024;
    private const int MaxChunkBytes = 32 * 1024;
    private const int ReadyFallbackMs = 2000;

    private readonly List<byte> _pending = new();
    private readonly object _pendingGate = new();

    private DispatcherQueueTimer? _flushTimer;
    private DispatcherQueueTimer? _retryTimer;
    private DispatcherQueueTimer? _readyFallback;

    private bool _initialized;
    private bool _pageReady;
    private bool _pageLoaded;
    private int _sentChunks;
    private int _ackedChunks;

    public TerminalHost()
    {
        InitializeComponent();
        // TabView 切换/布局变化后尺寸会变：主动让 xterm 重新 fit，避免行列停在旧值。
        // 用 LayoutUpdated 而不是 SizeChanged：TabView 首次布局时 WebView2 的
        // 尺寸可能先给一次 0/极小值，之后再被父容器撑开（SizeChanged 不一定再触发）。
        SizeChanged += (_, _) => SendCommand("fit");
        LayoutUpdated += OnLayoutUpdated;
    }

    /// <summary>键盘输入（已按 xterm 的编码规则转成字符串，直接写远端即可）。</summary>
    public event EventHandler<string>? Input;

    /// <summary>PTY 尺寸变化（cols/rows 由 xterm 的 fit 插件按真实像素反推）。</summary>
    public event EventHandler<(int Columns, int Rows)>? Resized;

    public event EventHandler<string>? TitleChanged;

    public event EventHandler? Bell;

    public event EventHandler<string>? SelectionChanged;

    public event EventHandler<string>? ErrorReceived;

    public event EventHandler<string>? Diagnostics;

    /// <summary>文档 load 完成：此时才可以安全地推送数据。</summary>
    public event EventHandler? PageLoaded;

    /// <summary>JS 已确认收到第 N 批数据（用于判断"真的进没进 xterm.js"）。</summary>
    public event EventHandler<(int Chunks, int Bytes, int Total)>? Ack;

    public bool IsReady => _pageReady && _pageLoaded;

    /// <summary>尚未投递给 JS 的字节数（用于背压）。</summary>
    public int PendingBytes
    {
        get
        {
            lock (_pendingGate)
            {
                return _pending.Count;
            }
        }
    }

    /// <summary>最近一次选区文本（JS 在 onSelectionChange 时推上来的）。</summary>
    public string LastSelection { get; private set; } = string.Empty;

    public async Task EnsureInitializedAsync()
    {
        if (_initialized)
        {
            return;
        }

        var queue = DispatcherQueue;
        _flushTimer = queue.CreateTimer();
        _flushTimer.Interval = TimeSpan.FromMilliseconds(FlushIntervalMs);
        _flushTimer.IsRepeating = false;
        _flushTimer.Tick += (_, _) => FlushPending();

        _retryTimer = queue.CreateTimer();
        _retryTimer.Interval = TimeSpan.FromMilliseconds(120);
        _retryTimer.IsRepeating = false;
        _retryTimer.Tick += (_, _) => FlushPending();

        _readyFallback = queue.CreateTimer();
        _readyFallback.Interval = TimeSpan.FromMilliseconds(ReadyFallbackMs);
        _readyFallback.IsRepeating = false;
        _readyFallback.Tick += (_, _) =>
        {
            if (_pageLoaded)
            {
                return;
            }

            _pageLoaded = true;
            LogBus.Instance.Warn("Terminal", "未收到 load 信号，超时后强制开始推送");
            FlushPending();
        };

        var environment = await WebViewEnvironmentProvider.GetAsync();
        await Web.EnsureCoreWebView2Async(environment);

        var core = Web.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.AreDevToolsEnabled =
            System.Diagnostics.Debugger.IsAttached ||
            Environment.GetEnvironmentVariable("SSHIVE_TERMINAL_DEVTOOLS") == "1";

        var folder = Path.Combine(AppContext.BaseDirectory, "Terminal");
        core.SetVirtualHostNameToFolderMapping(
            "terminal.sshive.local",
            folder,
            CoreWebView2HostResourceAccessKind.DenyCors);

        core.WebMessageReceived += OnWebMessageReceived;
        Web.Source = new Uri("https://terminal.sshive.local/terminal.html");
        _initialized = true;

        LogBus.Instance.Info("Terminal", $"终端宿主已初始化（页面目录：{folder}）");
    }

    /// <summary>把远端原始字节写进 xterm.js（线程安全，可在 SSH 读线程调用）。</summary>
    public void Write(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return;
        }

        var copy = bytes.ToArray();
        if (DispatcherQueue.HasThreadAccess)
        {
            Enqueue(copy);
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => Enqueue(copy));
        }
    }

    public void WriteText(string text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            Write(Encoding.UTF8.GetBytes(text));
        }
    }

    /// <summary>发送控制命令：focus / fit / clear / reset / scrollBottom / ping / diag。</summary>
    public void SendCommand(string command) => PostJson(TerminalEnvelope.Command(command));

    public void SetScrollSensitivity(int multiplier) =>
        PostJson(TerminalEnvelope.ScrollSensitivity(Math.Clamp(multiplier, 1, 10)));

    public void SetTheme(object theme) => PostJson(TerminalEnvelope.Theme(theme));

    /// <summary>把键盘焦点交给终端（切回终端页时调用）。</summary>
    public void FocusTerminal()
    {
        Web.Focus(FocusState.Programmatic);
        SendCommand("focus");

        try
        {
            var focused = XamlRoot is null
                ? null
                : Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot);
            LogBus.Instance.Info(
                "Terminal",
                $"请求终端焦点：XAML 焦点 = {focused?.GetType().Name ?? "null"}");
        }
        catch (Exception ex)
        {
            LogBus.Instance.Debug("Terminal", $"读取焦点状态失败：{ex.Message}");
        }
    }

    public async Task PasteFromClipboardAsync()
    {
        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Text))
            {
                return;
            }

            var text = await content.GetTextAsync();
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            // 交给 xterm.js 的 paste()：bracketed paste 开关在 JS 侧，由它决定是否包 ESC[200~
            PostJson(TerminalEnvelope.Paste(Convert.ToBase64String(Encoding.UTF8.GetBytes(text))));
            LogBus.Instance.Debug("Terminal", $"已粘贴 {text.Length} 字符");
        }
        catch (Exception ex)
        {
            LogBus.Instance.Warn("Terminal", $"读取剪贴板失败：{ex.Message}");
        }
    }

    /// <summary>复制当前选区。</summary>
    public void CopySelection() => CopyToClipboard(LastSelection);

    public void CopyToClipboard(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        LogBus.Instance.Debug("Terminal", $"已复制 {text.Length} 字符");
    }

    private double _lastWidth;
    private double _lastHeight;

    private void OnLayoutUpdated(object? sender, object e)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (Math.Abs(width - _lastWidth) < 1 && Math.Abs(height - _lastHeight) < 1)
        {
            return;
        }

        _lastWidth = width;
        _lastHeight = height;
        LogBus.Instance.Debug("Terminal", $"宿主尺寸 {width:0}x{height:0}");
        SendCommand("fit");
    }

    private void Enqueue(byte[] data)
    {
        lock (_pendingGate)
        {
            _pending.AddRange(data);
            if (_pending.Count >= FlushThresholdBytes)
            {
                FlushPending();
                return;
            }
        }

        _flushTimer?.Start();
    }

    private void FlushPending()
    {
        if (!_pageReady || !_pageLoaded)
        {
            if (_pending.Count > 0)
            {
                _retryTimer?.Start();
            }

            return;
        }

        while (true)
        {
            byte[] chunk;
            lock (_pendingGate)
            {
                if (_pending.Count == 0)
                {
                    return;
                }

                var take = Math.Min(_pending.Count, MaxChunkBytes);
                chunk = _pending.GetRange(0, take).ToArray();
                _pending.RemoveRange(0, take);
            }

            if (!PostJson(TerminalEnvelope.Data(Convert.ToBase64String(chunk))))
            {
                lock (_pendingGate)
                {
                    _pending.InsertRange(0, chunk);
                }

                _retryTimer?.Start();
                return;
            }

            _sentChunks++;
            LogBus.Instance.Trace("Terminal", $"已投递 {chunk.Length} 字节（第 {_sentChunks} 批）");
        }
    }

    private bool PostJson(string json)
    {
        var core = Web.CoreWebView2;
        if (core is null)
        {
            return false;
        }

        try
        {
            core.PostWebMessageAsJson(json);
            return true;
        }
        catch (Exception ex)
        {
            LogBus.Instance.Warn("Terminal", $"投递失败：{ex.Message}");
            return false;
        }
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        TerminalMessage message;
        try
        {
            message = TerminalMessage.Parse(args.WebMessageAsJson);
        }
        catch (Exception ex)
        {
            LogBus.Instance.Warn("Terminal", $"消息解析失败：{ex.Message}");
            return;
        }

        switch (message.Type)
        {
            case "ready":
                _pageReady = true;
                _readyFallback?.Start();
                LogBus.Instance.Debug("Terminal", "xterm.js 页面就绪");
                Diagnostics?.Invoke(this, message.Text ?? string.Empty);
                break;

            case "loaded":
                _readyFallback?.Stop();
                _pageLoaded = true;
                LogBus.Instance.Debug("Terminal", "文档 load 完成，开始推送");
                SendCommand("ping");
                PageLoaded?.Invoke(this, EventArgs.Empty);
                FlushPending();
                break;

            case "input":
                Input?.Invoke(this, message.Text ?? string.Empty);
                break;

            case "resize":
                Resized?.Invoke(this, (message.Columns, message.Rows));
                break;

            case "title":
                TitleChanged?.Invoke(this, message.Text ?? string.Empty);
                break;

            case "bell":
                Bell?.Invoke(this, EventArgs.Empty);
                break;

            case "selection":
                LastSelection = message.Text ?? string.Empty;
                SelectionChanged?.Invoke(this, LastSelection);
                break;

            case "copy":
                CopyToClipboard(message.Text ?? string.Empty);
                break;

            case "openurl":
                OpenExternal(message.Text);
                break;

            case "ack":
                _ackedChunks = message.Chunks;
                if (_ackedChunks <= 3)
                {
                    LogBus.Instance.Info(
                        "Terminal",
                        $"JS 已确认第 {message.Chunks} 批（本批 {message.Bytes} 字节，累计 {message.Total}）");
                }
                else
                {
                    LogBus.Instance.Trace(
                        "Terminal",
                        $"JS 已确认第 {message.Chunks} 批（累计 {message.Total} 字节）");
                }

                Ack?.Invoke(this, (message.Chunks, message.Bytes, message.Total));
                break;

            case "diag":
                LogBus.Instance.Info("Terminal", $"[diag] {message.Text}");
                Diagnostics?.Invoke(this, message.Text ?? string.Empty);
                break;

            case "error":
                LogBus.Instance.Error("Terminal", message.Text ?? "未知错误");
                ErrorReceived?.Invoke(this, message.Text ?? string.Empty);
                break;

            default:
                LogBus.Instance.Debug("Terminal", $"未知消息类型：{message.Type}");
                break;
        }
    }

    private void OpenExternal(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return;
        }

        _ = Windows.System.Launcher.LaunchUriAsync(uri);
    }

    /// <summary>
    /// 从输入框点进终端时，先经 ImeRelay 中转一次再交给 WebView2：
    /// 直接让 WebView2 拿到焦点会让 TSF 的文档管理器指错，中文输入法失效（WinUI 3 + WebView2 已知问题）。
    /// </summary>
    private void OnWebGettingFocus(UIElement sender, Microsoft.UI.Xaml.Input.GettingFocusEventArgs args)
    {
        if (!_initialized || Web.CoreWebView2 is null)
        {
            return;
        }

        if (args.OldFocusedElement is not (TextBox or PasswordBox or RichEditBox))
        {
            return;
        }

        if (!args.TrySetNewFocusedElement(ImeRelay))
        {
            DispatcherQueue.TryEnqueue(() => ImeRelay.Focus(FocusState.Programmatic));
        }

        DispatcherQueue.TryEnqueue(
            DispatcherQueuePriority.Low,
            () => Web.Focus(FocusState.Programmatic));
    }
}
