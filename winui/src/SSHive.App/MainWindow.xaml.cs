using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SSHive.App.Services;
using SSHive.App.Views;
using SSHive.Core.Update;
using Windows.Graphics;

namespace SSHive.App;

public sealed partial class MainWindow : Window
{
    private static readonly Dictionary<string, Func<UIElement>> PageFactories = new(StringComparer.Ordinal)
    {
        ["servers"] = static () => new ServersPage(),
        ["tunnels"] = static () => new TunnelsPage(),
        ["web"] = static () => new WebTabsPage(),
        ["terminal"] = static () => new TerminalTabsPage(),
        ["files"] = static () => new FilesPage(),
        ["logs"] = static () => new LogsPage(),
        ["settings"] = static () => new SettingsPage(),
    };

    /// <summary>
    /// 页面实例常驻：与 Flutter 版的 IndexedStack 一致，切换导航不重建页面，
    /// 网页/终端/文件会话因此不会因为切走而销毁。
    /// </summary>
    private readonly Dictionary<string, UIElement> _pages = new(StringComparer.Ordinal);

    public MainWindow()
    {
        InitializeComponent();

        Title = "SSHive";
        App.MainWindowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarDragRegion);
        SystemBackdrop = new MicaBackdrop();

        ConfigureWindow();
        ApplyIcon();
        UpdateStatus();

        Nav.SelectionChanged += OnNavSelectionChanged;
        Activated += OnWindowActivated;

        AppState.Instance.Changed += OnAppStateChanged;
        NavigationService.Instance.PageRequested += OnPageRequested;
        Closed += OnWindowClosed;

        // 排障/自动化用：SSHIVE_START_PAGE=terminal 直接打开某个分区。
        var startTag = Environment.GetEnvironmentVariable("SSHIVE_START_PAGE");
        var startItem = Nav.MenuItems
            .OfType<NavigationViewItem>()
            .FirstOrDefault(item => item.Tag is string tag && string.Equals(tag, startTag, StringComparison.Ordinal));
        Nav.SelectedItem = startItem ?? Nav.MenuItems[0];
        _ = CheckForUpdatesAsync();
        ShowPage(startItem?.Tag as string ?? "servers");
    }

    private void ApplyIcon()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app_icon.ico");
        if (!File.Exists(iconPath))
        {
            return;
        }

        AppWindow.SetIcon(iconPath);
        try
        {
            TitleIcon.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(iconPath));
        }
        catch
        {
            // 图标只是装饰，失败不影响功能
        }
    }

    private void ConfigureWindow()
    {
        const int width = 1280;
        const int height = 820;

        var appWindow = AppWindow;
        var display = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);
        var work = display.WorkArea;
        var x = work.X + Math.Max(0, (work.Width - width) / 2);
        var y = work.Y + Math.Max(0, (work.Height - height) / 2);
        appWindow.MoveAndResize(new RectInt32(x, y, width, height));

        // Mica 背景下的系统按钮：透明底，前景跟随主题
        var titleBar = appWindow.TitleBar;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
    }

    private void OnAppStateChanged(object? sender, EventArgs e)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            UpdateStatus();
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => UpdateStatus());
        }
    }

    private void OnPageRequested(string tag)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            SelectPage(tag);
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => SelectPage(tag));
        }
    }

    private void SelectPage(string tag)
    {
        foreach (var item in Nav.MenuItems.OfType<NavigationViewItem>())
        {
            if (item.Tag is string itemTag && string.Equals(itemTag, tag, StringComparison.Ordinal))
            {
                Nav.SelectedItem = item;
                ShowPage(tag);
                return;
            }
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        AppState.Instance.Changed -= OnAppStateChanged;
        NavigationService.Instance.PageRequested -= OnPageRequested;
        // 退出前停隧道/断连接，避免远端残留会话
        try
        {
            AppState.Instance.ShutdownAsync().GetAwaiter().GetResult();
        }
        catch
        {
            // 退出路径不抛
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            return;
        }

        // 窗口刚激活时 Win32 焦点还在窗口上：终端需要显式再要一次焦点，
        // 否则"启动后直接打字"会落到导航栏（表现为按键无效）。
        if (ContentHost.Content is TerminalTabsPage terminalPage)
        {
            DispatcherQueue.TryEnqueue(() => terminalPage.BringTerminalFocus());
        }
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: string tag })
        {
            ShowPage(tag);
        }
    }

    private void ShowPage(string tag)
    {
        if (!_pages.TryGetValue(tag, out var page))
        {
            if (!PageFactories.TryGetValue(tag, out var factory))
            {
                return;
            }

            page = factory();
            _pages[tag] = page;
        }

        if (!ReferenceEquals(ContentHost.Content, page))
        {
            ContentHost.Content = page;
        }

        if (page is TerminalTabsPage terminalPage)
        {
            DispatcherQueue.TryEnqueue(() => terminalPage.BringTerminalFocus());
        }
    }

    private string? _updateBadge;

    private async Task CheckForUpdatesAsync()
    {
        try
        {
            var info = await UpdateNotifier.CheckAsync();
            if (info is { Status: SSHive.Core.Update.UpdateStatus.Available } &&
                !UpdateService.IsSkipped(info, AppState.Instance.Preferences.SkippedVersion))
            {
                _updateBadge = $"发现新版本 v{info.LatestVersion}（点击更新）　·　";
                DispatcherQueue.TryEnqueue(() => UpdateStatus());
            }
        }
        catch
        {
            // 更新检查失败不影响启动
        }
    }

    private void OnStatusTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (_updateBadge is not null)
        {
            NavigationService.Instance.GoToPage("settings");
        }
    }

    private void UpdateStatus()
    {
        var state = AppState.Instance;
        var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "2.0.0";
        var connected = state.Servers.Count(s => state.SessionOf(s.Id)?.IsConnected == true);
        var running = state.Tunnels.Count(t => state.RuntimeOf(t.Id)?.IsRunning == true);
        StatusText.Text =
            $"{_updateBadge}v{version}　·　{state.Servers.Count} 个服务器（{connected} 已连接）　·　" +
            $"{state.Tunnels.Count} 条隧道（{running} 运行中）";
    }
}
