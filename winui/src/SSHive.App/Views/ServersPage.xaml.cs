using Microsoft.UI;
using Windows.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using SSHive.App.Services;
using SSHive.App.Views.Dialogs;
using SSHive.Core.Logging;
using SSHive.Core.Models;
using SSHive.Core.Ssh;

namespace SSHive.App.Views;

/// <summary>服务器页：卡片列表、连接/断开、编辑/删除、ssh 命令导入。</summary>
public sealed partial class ServersPage : UserControl
{
    private bool _subscribed;

    public ServersPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            AppState.Instance.Changed += OnStateChanged;
            _subscribed = true;
        }

        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            AppState.Instance.Changed -= OnStateChanged;
            _subscribed = false;
        }
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            Refresh();
        }
        else
        {
            DispatcherQueue.TryEnqueue(Refresh);
        }
    }

    private void Refresh()
    {
        var state = AppState.Instance;
        SummaryText.Text = $"{state.Servers.Count} 个";

        ListPanel.Children.Clear();
        if (state.Servers.Count == 0)
        {
            ListPanel.Children.Add(BuildEmptyHint());
            return;
        }

        foreach (var server in state.Servers.ToList())
        {
            ListPanel.Children.Add(BuildCard(server));
        }
    }

    private static UIElement BuildEmptyHint()
    {
        var panel = new StackPanel
        {
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 60, 0, 0),
        };
        panel.Children.Add(new TextBlock
        {
            Text = "还没有服务器配置",
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        panel.Children.Add(new TextBlock
        {
            Text = "点右上角「添加服务器」，或从 ssh 命令导入",
            Foreground = GetBrush("TextFillColorSecondaryBrush", Colors.Gray),
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        return panel;
    }

    private UIElement BuildCard(ServerConfig server)
    {
        var state = AppState.Instance;
        var session = state.SessionOf(server.Id);
        var status = session?.Status ?? SshStatus.Disconnected;

        var card = new Border
        {
            Padding = new Thickness(14, 12, 10, 10),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = GetBrush("CardStrokeColorDefaultBrush", Colors.DimGray),
            Background = GetBrush("CardBackgroundFillColorDefaultBrush", Colors.Transparent),
        };

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var (color, label) = status switch
        {
            SshStatus.Connected => (Colors.LimeGreen, "已连接"),
            SshStatus.Connecting => (Colors.Orange, "连接中…"),
            SshStatus.Error => (Colors.Red, "连接失败"),
            _ => (Colors.Gray, "未连接"),
        };

        var dot = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = new SolidColorBrush(color),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 6, 0, 0),
        };
        Grid.SetColumn(dot, 0);
        grid.Children.Add(dot);

        var info = new StackPanel { Spacing = 2 };
        Grid.SetColumn(info, 1);
        info.Children.Add(new TextBlock
        {
            Text = server.DisplayName,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });

        var detail = $"{server.Username}@{server.Host}:{server.Port} · " +
                     (server.UseKey ? "密钥" : "密码") +
                     (server.SocksPort > 0 ? $" · SOCKS5:{server.SocksPort}" : string.Empty);
        info.Children.Add(new TextBlock
        {
            Text = detail,
            Foreground = GetBrush("TextFillColorSecondaryBrush", Colors.Gray),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var statusText = status switch
        {
            SshStatus.Error => session?.Error ?? "连接失败",
            SshStatus.Connected => $"主机指纹 {session?.HostFingerprint ?? server.HostFingerprint}",
            _ => label,
        };
        info.Children.Add(new TextBlock
        {
            Text = statusText,
            Foreground = new SolidColorBrush(color),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        grid.Children.Add(info);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(actions, 2);

        if (status != SshStatus.Disconnected)
        {
            var files = new Button { Content = "文件" };
            AutomationProperties.SetAutomationId(files, $"Files_{server.Id}");
            files.Click += (_, _) =>
            {
                NavigationService.Instance.ShowFiles(server.Id);
                NavigationService.Instance.GoToPage("files");
            };
            actions.Children.Add(files);
        }

        var connect = new Button
        {
            Content = status is SshStatus.Connected or SshStatus.Connecting ? "断开" : "连接",
        };
        AutomationProperties.SetAutomationId(connect, $"Connect_{server.Id}");
        if (status is SshStatus.Disconnected or SshStatus.Error)
        {
            connect.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        }

        connect.Click += async (_, _) =>
        {
            if (status is SshStatus.Connected or SshStatus.Connecting)
            {
                await AppState.Instance.DisconnectServerAsync(server.Id);
            }
            else
            {
                await AppState.Instance.ConnectServerAsync(server.Id);
            }
        };
        actions.Children.Add(connect);

        var edit = new Button { Content = "编辑" };
        AutomationProperties.SetAutomationId(edit, $"Edit_{server.Id}");
        edit.Click += async (_, _) => await EditServerAsync(server);
        actions.Children.Add(edit);

        var delete = new Button { Content = "删除" };
        AutomationProperties.SetAutomationId(delete, $"Delete_{server.Id}");
        delete.Click += async (_, _) => await DeleteServerAsync(server);
        actions.Children.Add(delete);

        grid.Children.Add(actions);
        card.Child = grid;
        return card;
    }

    private async Task EditServerAsync(ServerConfig server)
    {
        var dialog = new ServerEditDialog(server);
        var result = await dialog.ShowAsync(XamlRoot);
        if (result != ContentDialogResult.Primary || dialog.Result is null)
        {
            return;
        }

        await AppState.Instance.UpdateServerAsync(dialog.Result);
    }

    private async Task DeleteServerAsync(ServerConfig server)
    {
        var dialog = new ContentDialog
        {
            Title = "删除服务器",
            Content = $"确定删除「{server.DisplayName}」？\n相关隧道也会一并删除。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await AppState.Instance.DeleteServerAsync(server.Id);
        }
    }

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ServerEditDialog();
        if (await dialog.ShowAsync(XamlRoot) == ContentDialogResult.Primary && dialog.Result is not null)
        {
            await AppState.Instance.AddServerAsync(dialog.Result);
        }
    }

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ImportSshDialog();
        if (await dialog.ShowAsync(XamlRoot) != ContentDialogResult.Primary || dialog.Result is null)
        {
            return;
        }

        var parsed = dialog.Result;
        var server = new ServerConfig
        {
            Host = parsed.Host ?? string.Empty,
            Port = parsed.Port,
            Username = parsed.Username ?? string.Empty,
            AuthType = "password",
            SocksPort = parsed.SocksPort ?? 0,
        };
        await AppState.Instance.AddServerAsync(server);

        foreach (var tunnel in parsed.Tunnels)
        {
            await AppState.Instance.AddTunnelAsync(new TunnelConfig
            {
                ServerId = server.Id,
                Name = $"{tunnel.RemoteHost}:{tunnel.RemotePort}",
                LocalPort = tunnel.LocalPort,
                RemoteHost = tunnel.RemoteHost,
                RemotePort = tunnel.RemotePort,
                AutoStart = true,
                OpenOnStart = false,
            });
        }

        LogBus.Instance.Info(
            "SSH",
            $"已导入服务器 {server.Host}:{server.Port}（隧道 {parsed.Tunnels.Count} 条），请补充密码或私钥");
    }

    private static Brush GetBrush(string key, Color fallback) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(fallback);
}
