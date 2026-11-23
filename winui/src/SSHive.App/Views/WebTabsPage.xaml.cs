using Microsoft.UI;
using Windows.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SSHive.App.Services;
using SSHive.App.Views.Dialogs;
using SSHive.Core.Logging;

namespace SSHive.App.Views;

/// <summary>网页页：多标签浏览器（页面常驻，Cookie 持久）。标签条自绘，WebView2 常驻内容区。</summary>
public sealed partial class WebTabsPage : UserControl
{
    private readonly Dictionary<WebSession, Border> _chips = new();
    private bool _initialized;

    public WebTabsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var manager = WebSessionManager.Instance;
        manager.SessionOpened -= OnSessionOpened;
        manager.SessionClosed -= OnSessionClosed;
        manager.Changed -= OnManagerChanged;
        manager.SessionOpened += OnSessionOpened;
        manager.SessionClosed += OnSessionClosed;
        manager.Changed += OnManagerChanged;

        NavigationService.Instance.WebTabRequested -= OnWebTabRequested;
        NavigationService.Instance.WebTabRequested += OnWebTabRequested;

        if (!_initialized)
        {
            _initialized = true;
            manager.Restore();
            foreach (var session in manager.Sessions.ToList())
            {
                AddTab(session);
            }
        }

        UpdateTabStrip();
        SyncVisibility();
        UpdateToolbar();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        var manager = WebSessionManager.Instance;
        manager.SessionOpened -= OnSessionOpened;
        manager.SessionClosed -= OnSessionClosed;
        manager.Changed -= OnManagerChanged;
        NavigationService.Instance.WebTabRequested -= OnWebTabRequested;
    }

    private void OnWebTabRequested(Uri url, string? title, string? tunnelId) =>
        WebSessionManager.Instance.Open(url, title, tunnelId);

    private void OnSessionOpened(object? sender, WebSession session)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => OnSessionOpened(sender, session));
            return;
        }

        AddTab(session);
        UpdateTabStrip();
        SyncVisibility();
        UpdateToolbar();
    }

    private void OnSessionClosed(object? sender, WebSession session)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => OnSessionClosed(sender, session));
            return;
        }

        if (session.View is { } view)
        {
            WebArea.Children.Remove(view);
        }

        _chips.Remove(session);
        UpdateTabStrip();
        SyncVisibility();
        UpdateToolbar();
    }

    private void OnManagerChanged(object? sender, EventArgs e)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => OnManagerChanged(sender, e));
            return;
        }

        UpdateTabStrip();
        UpdateToolbar();
    }

    private void AddTab(WebSession session)
    {
        if (_chips.ContainsKey(session))
        {
            return;
        }

        var view = session.View ?? session.EnsureView();
        WebArea.Children.Add(view);
        _chips[session] = new Border();
        _ = InitializeSessionAsync(session);
    }

    private async Task InitializeSessionAsync(WebSession session)
    {
        try
        {
            var environment = await WebViewEnvironmentProvider.GetAsync();
            var target = await WebTokenRefresher.RefreshAsync(session) ?? session.Url;
            await session.InitializeAsync(environment, target);
        }
        catch (Exception ex)
        {
            session.Error = ex.Message;
            LogBus.Instance.Error("Web", $"WebView 初始化失败：{ex}");
        }
    }

    private void UpdateTabStrip()
    {
        TabStrip.Children.Clear();
        _chips.Clear();

        var manager = WebSessionManager.Instance;
        for (var i = 0; i < manager.Sessions.Count; i++)
        {
            var session = manager.Sessions[i];
            var index = i;
            var active = i == manager.ActiveIndex;

            var chip = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 4, 4, 4),
                Background = active
                    ? GetBrush("AccentFillColorDefaultBrush", Colors.SteelBlue)
                    : GetBrush("CardBackgroundFillColorDefaultBrush", Colors.Transparent),
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(new TextBlock
            {
                Text = session.Loading ? "… " + session.DisplayTitle : session.DisplayTitle,
                MaxWidth = 200,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = active
                    ? GetBrush("TextOnAccentFillColorPrimaryBrush", Colors.White)
                    : GetBrush("TextFillColorPrimaryBrush", Colors.White),
            });

            var close = new Button
            {
                Content = "✕",
                FontSize = 10,
                Padding = new Thickness(6, 0, 6, 0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            close.Click += (_, _) => WebSessionManager.Instance.Close(index);
            row.Children.Add(close);

            chip.Child = row;
            chip.PointerPressed += (_, _) => WebSessionManager.Instance.Activate(index);
            TabStrip.Children.Add(chip);
            _chips[session] = chip;
        }

        if (manager.Sessions.Count == 0)
        {
            TabStrip.Children.Add(new TextBlock
            {
                Text = "点「+」新建网页标签",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
                Foreground = GetBrush("TextFillColorSecondaryBrush", Colors.Gray),
                Margin = new Thickness(4, 0, 0, 0),
            });
        }

        SyncVisibility();
    }

    private void SyncVisibility()
    {
        var manager = WebSessionManager.Instance;
        for (var i = 0; i < manager.Sessions.Count; i++)
        {
            if (manager.Sessions[i].View is { } view)
            {
                view.Visibility = i == manager.ActiveIndex ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    private void UpdateToolbar()
    {
        var active = WebSessionManager.Instance.Active;
        TitleText.Text = active?.Url.ToString() ?? string.Empty;

        var core = active?.View?.CoreWebView2;
        BackButton.IsEnabled = core?.CanGoBack == true;
        ForwardButton.IsEnabled = core?.CanGoForward == true;
        RefreshButton.IsEnabled = active is not null;
        ExternalButton.IsEnabled = active is not null;
    }

    private async void OnAddTabClick(object sender, RoutedEventArgs e)
    {
        var dialog = new NewWebTabDialog();
        if (await dialog.ShowAsync(XamlRoot) == ContentDialogResult.Primary && dialog.Result is not null)
        {
            WebSessionManager.Instance.Open(dialog.Result, dialog.Result.Host, dialog.TunnelId);
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        var core = WebSessionManager.Instance.Active?.View?.CoreWebView2;
        if (core?.CanGoBack == true)
        {
            core.GoBack();
        }
    }

    private void OnForwardClick(object sender, RoutedEventArgs e)
    {
        var core = WebSessionManager.Instance.Active?.View?.CoreWebView2;
        if (core?.CanGoForward == true)
        {
            core.GoForward();
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        var active = WebSessionManager.Instance.Active;
        if (active is not null)
        {
            await active.ReloadAsync();
        }
    }

    private async void OnExternalClick(object sender, RoutedEventArgs e)
    {
        var active = WebSessionManager.Instance.Active;
        if (active is null)
        {
            return;
        }

        var uri = active.CurrentUrl ?? active.Url;
        var originalToken = GetQuery(active.Url, "token");
        if (!string.IsNullOrEmpty(originalToken) &&
            uri.Host == active.Url.Host &&
            uri.Port == active.Url.Port &&
            string.IsNullOrEmpty(GetQuery(uri, "token")))
        {
            uri = new UriBuilder(uri) { Query = AppendQuery(uri.Query, "token", originalToken) }.Uri;
        }

        await Windows.System.Launcher.LaunchUriAsync(uri);
    }

    private void OnClearCookiesClick(object sender, RoutedEventArgs e) =>
        WebSessionManager.Instance.ClearCookies();

    private static string? GetQuery(Uri uri, string key)
    {
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = part.IndexOf('=');
            if (index > 0 && string.Equals(part[..index], key, StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(part[(index + 1)..]);
            }
        }

        return null;
    }

    private static string AppendQuery(string query, string key, string value)
    {
        var trimmed = query.TrimStart('?');
        return string.IsNullOrEmpty(trimmed)
            ? $"{key}={Uri.EscapeDataString(value)}"
            : $"{trimmed}&{key}={Uri.EscapeDataString(value)}";
    }

    private static Brush GetBrush(string key, Color fallback) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(fallback);
}
