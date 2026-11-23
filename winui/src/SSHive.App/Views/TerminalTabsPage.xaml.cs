using Microsoft.UI;
using Windows.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SSHive.App.Services;
using SSHive.App.Terminal;
using SSHive.App.Views.Dialogs;
using SSHive.Core.Logging;
using SSHive.Core.Models;

namespace SSHive.App.Views;

/// <summary>
/// 终端页：多标签，每个标签一个 SSH PTY + xterm.js（WebView2）。
/// 标签条自绘、所有宿主常驻同一个 Grid 里按可见性切换——
/// TabView 的内容区不会把 UserControl 撑满（实测高度只有 1px），终端必须自己控制布局。
/// </summary>
public sealed partial class TerminalTabsPage : UserControl
{
    private readonly List<TerminalSession> _sessions = new();
    private int _activeIndex = -1;

    public TerminalTabsPage()
    {
        InitializeComponent();
        BuildKeyBar();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        NavigationService.Instance.TerminalRequested -= OnTerminalRequested;
        NavigationService.Instance.TerminalRequested += OnTerminalRequested;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        NavigationService.Instance.TerminalRequested -= OnTerminalRequested;
    }

    private void OnTerminalRequested(string serverId, string? startDirectory)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => OnTerminalRequested(serverId, startDirectory));
            return;
        }

        _ = OpenSessionAsync(serverId, startDirectory);
    }

    private void BuildKeyBar()
    {
        (string Label, string Sequence)[] keys =
        {
            ("Ctrl+C", "\u0003"),
            ("Ctrl+D", "\u0004"),
            ("Ctrl+L", "\u000c"),
            ("Ctrl+Z", "\u001a"),
            ("Ctrl+R", "\u0012"),
            ("Tab", "\t"),
            ("Esc", "\u001b"),
            ("↑", "\u001b[A"),
            ("↓", "\u001b[B"),
            ("→", "\u001b[C"),
            ("←", "\u001b[D"),
            ("Home", "\u001b[H"),
            ("End", "\u001b[F"),
        };

        foreach (var (label, sequence) in keys)
        {
            var button = new Button { Content = label, FontSize = 12 };
            AutomationProperties.SetAutomationId(button, "Key_" + label);
            button.Click += (_, _) => Active?.SendSequence(sequence);
            KeyBar.Children.Add(button);
        }
    }

    private TerminalSession? Active =>
        _activeIndex >= 0 && _activeIndex < _sessions.Count ? _sessions[_activeIndex] : null;

    private async void OnNewTerminalClick(object sender, RoutedEventArgs e) => await ShowNewTerminalAsync();

    private async Task ShowNewTerminalAsync()
    {
        var dialog = new NewTerminalDialog();
        if (await dialog.ShowAsync(XamlRoot) != ContentDialogResult.Primary || dialog.SelectedServerId is null)
        {
            return;
        }

        await OpenSessionAsync(dialog.SelectedServerId, null);
    }

    private async Task OpenSessionAsync(string serverId, string? startDirectory)
    {
        var state = AppState.Instance;
        var ssh = state.SessionOf(serverId);
        if (ssh is null || !ssh.IsConnected)
        {
            LogBus.Instance.Warn("Terminal", "服务器未连接，无法打开终端");
            StatusText.Text = "服务器未连接，请先在「服务器」页连接";
            return;
        }

        var server = state.Servers.FirstOrDefault(s => s.Id == serverId);
        var host = new TerminalHost();
        var session = new TerminalSession(serverId, server?.DisplayName ?? serverId, host);
        if (!string.IsNullOrEmpty(startDirectory))
        {
            session.Title = $"{session.Title} · {startDirectory}";
        }

        session.Changed += (_, _) => OnSessionChanged(session);

        TerminalArea.Children.Add(host);
        _sessions.Add(session);
        _activeIndex = _sessions.Count - 1;
        UpdateTabStrip();
        SyncVisibility();

        try
        {
            await host.EnsureInitializedAsync();
            await session.ConnectAsync(ssh, startDirectory);
            StatusText.Text = $"{server?.DisplayName} · {session.Title}";
            host.FocusTerminal();
        }
        catch (Exception ex)
        {
            LogBus.Instance.Error("Terminal", $"打开终端失败：{ex}");
            StatusText.Text = $"打开终端失败：{ex.Message}";
        }
    }

    private void OnSessionChanged(TerminalSession session)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            DispatcherQueue.TryEnqueue(() => OnSessionChanged(session));
            return;
        }

        UpdateTabStrip();

        if (ReferenceEquals(session, Active))
        {
            StatusText.Text = session.Connected
                ? $"{session.ServerName} · {session.Title}"
                : $"{session.Title}：{session.Error ?? "已断开"}";
        }
    }

    private void UpdateTabStrip()
    {
        TabStrip.Children.Clear();

        for (var i = 0; i < _sessions.Count; i++)
        {
            var session = _sessions[i];
            var index = i;
            var active = i == _activeIndex;

            var chip = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 4, 4, 4),
                Background = active
                    ? GetBrush("AccentFillColorDefaultBrush", Colors.SteelBlue)
                    : GetBrush("CardBackgroundFillColorDefaultBrush", Colors.Transparent),
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var label = new TextBlock
            {
                Text = session.Title,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 220,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = active
                    ? GetBrush("TextOnAccentFillColorPrimaryBrush", Colors.White)
                    : GetBrush("TextFillColorPrimaryBrush", Colors.White),
            };
            row.Children.Add(label);

            var close = new Button
            {
                Content = "✕",
                FontSize = 10,
                Padding = new Thickness(6, 0, 6, 0),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            AutomationProperties.SetAutomationId(close, $"CloseTerminal_{i}");
            close.Click += async (_, _) => await CloseSessionAsync(index);
            row.Children.Add(close);

            chip.Child = row;
            chip.PointerPressed += (_, _) => Activate(index);
            AutomationProperties.SetAutomationId(chip, $"TerminalTab_{i}");
            TabStrip.Children.Add(chip);
        }

        if (_sessions.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "点「新建终端」打开一个 SSH 会话",
                Margin = new Thickness(4, 2, 0, 2),
                Foreground = GetBrush("TextFillColorSecondaryBrush", Colors.Gray),
                FontSize = 12,
            };
            TabStrip.Children.Add(empty);
        }
    }

    private void Activate(int index)
    {
        if (index < 0 || index >= _sessions.Count)
        {
            return;
        }

        _activeIndex = index;
        UpdateTabStrip();
        SyncVisibility();

        var session = Active;
        if (session is not null)
        {
            session.Host.FocusTerminal();
            StatusText.Text = session.Connected
                ? $"{session.ServerName} · {session.Title}"
                : $"{session.Title}：{session.Error ?? "已断开"}";
        }
    }

    private void SyncVisibility()
    {
        for (var i = 0; i < _sessions.Count; i++)
        {
            _sessions[i].Host.Visibility = i == _activeIndex ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private async Task CloseSessionAsync(int index)
    {
        if (index < 0 || index >= _sessions.Count)
        {
            return;
        }

        var session = _sessions[index];
        _sessions.RemoveAt(index);
        TerminalArea.Children.Remove(session.Host);

        if (_activeIndex >= _sessions.Count)
        {
            _activeIndex = _sessions.Count - 1;
        }

        UpdateTabStrip();
        SyncVisibility();

        await session.CloseAsync();
        session.Dispose();
        StatusText.Text = string.Empty;
    }

    private void OnCopyClick(object sender, RoutedEventArgs e) => Active?.Host.CopySelection();

    private async void OnPasteClick(object sender, RoutedEventArgs e)
    {
        if (Active is { } session)
        {
            await session.Host.PasteFromClipboardAsync();
            session.Host.FocusTerminal();
        }
    }

    private void OnClearClick(object sender, RoutedEventArgs e) => Active?.Host.SendCommand("clear");

    private async void OnCloseClick(object sender, RoutedEventArgs e) => await CloseSessionAsync(_activeIndex);

    public void BringTerminalFocus() => Active?.Host.FocusTerminal();

    private static Brush GetBrush(string key, Color fallback) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(fallback);
}
