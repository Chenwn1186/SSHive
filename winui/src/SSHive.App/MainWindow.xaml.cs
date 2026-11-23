using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SSHive.App.Services;
using SSHive.App.Views;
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
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarDragRegion);
        SystemBackdrop = new MicaBackdrop();

        ConfigureWindow();
        UpdateStatus();

        Nav.SelectionChanged += OnNavSelectionChanged;
        Activated += OnWindowActivated;

        // 排障/自动化用：SSHIVE_START_PAGE=terminal 直接打开某个分区。
        var startTag = Environment.GetEnvironmentVariable("SSHIVE_START_PAGE");
        var startItem = Nav.MenuItems
            .OfType<NavigationViewItem>()
            .FirstOrDefault(item => item.Tag is string tag && string.Equals(tag, startTag, StringComparison.Ordinal));
        Nav.SelectedItem = startItem ?? Nav.MenuItems[0];
        ShowPage(startItem?.Tag as string ?? "servers");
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

    private void UpdateStatus()
    {
        var host = AppHost.Instance;
        var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "2.0.0";
        StatusText.Text =
            $"v{version}　·　{host.Settings.Servers.Count} 个服务器　·　{host.Settings.Tunnels.Count} 条隧道";
    }
}
