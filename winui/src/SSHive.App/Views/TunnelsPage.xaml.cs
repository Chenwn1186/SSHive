using Microsoft.UI;
using Windows.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SSHive.App.Services;
using SSHive.App.Views.Dialogs;
using SSHive.Core.Models;
using SSHive.Core.Tunnels;

namespace SSHive.App.Views;

/// <summary>隧道页：卡片列表、启停、打开网页、编辑/删除。</summary>
public sealed partial class TunnelsPage : UserControl
{
    private bool _subscribed;

    public TunnelsPage()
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
        var running = state.Tunnels.Count(t => state.RuntimeOf(t.Id)?.IsRunning == true);
        SummaryText.Text = $"{state.Tunnels.Count} 条 · {running} 运行中";

        ListPanel.Children.Clear();
        if (state.Tunnels.Count == 0)
        {
            ListPanel.Children.Add(new TextBlock
            {
                Text = "还没有隧道配置，点右上角「添加隧道」",
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 60, 0, 0),
                Foreground = GetBrush("TextFillColorSecondaryBrush", Colors.Gray),
            });
            return;
        }

        foreach (var tunnel in state.Tunnels.ToList())
        {
            ListPanel.Children.Add(BuildCard(tunnel));
        }
    }

    private UIElement BuildCard(TunnelConfig tunnel)
    {
        var state = AppState.Instance;
        var runtime = state.RuntimeOf(tunnel.Id);
        var status = runtime?.Status ?? TunnelStatus.Stopped;
        var server = state.Servers.FirstOrDefault(s => s.Id == tunnel.ServerId);

        var card = new Border
        {
            Padding = new Thickness(14, 10, 10, 10),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = GetBrush("CardStrokeColorDefaultBrush", Colors.DimGray),
            Background = GetBrush("CardBackgroundFillColorDefaultBrush", Colors.Transparent),
        };

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var toggle = new ToggleSwitch
        {
            IsOn = status == TunnelStatus.Running,
            OnContent = string.Empty,
            OffContent = string.Empty,
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(toggle, $"TunnelToggle_{tunnel.Id}");
        toggle.Toggled += async (_, _) =>
        {
            if (toggle.IsOn)
            {
                await AppState.Instance.StartTunnelAsync(tunnel.Id);
            }
            else
            {
                await AppState.Instance.StopTunnelAsync(tunnel.Id);
            }
        };
        Grid.SetColumn(toggle, 0);
        grid.Children.Add(toggle);

        var info = new StackPanel { Spacing = 2 };
        Grid.SetColumn(info, 1);
        info.Children.Add(new TextBlock
        {
            Text = tunnel.DisplayName,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        info.Children.Add(new TextBlock
        {
            Text = tunnel.Summary,
            Foreground = GetBrush("TextFillColorSecondaryBrush", Colors.Gray),
            FontSize = 12,
        });
        info.Children.Add(new TextBlock
        {
            Text = server is null ? "服务器：已删除" : $"服务器：{server.DisplayName}",
            Foreground = GetBrush("TextFillColorTertiaryBrush", Colors.Gray),
            FontSize = 12,
        });

        if (status == TunnelStatus.Error && runtime?.Error is not null)
        {
            info.Children.Add(new TextBlock
            {
                Text = runtime.Error,
                Foreground = new SolidColorBrush(Colors.Red),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
            });
        }

        grid.Children.Add(info);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(actions, 2);

        var open = new Button
        {
            Content = "打开",
            IsEnabled = status == TunnelStatus.Running,
        };
        AutomationProperties.SetAutomationId(open, $"TunnelOpen_{tunnel.Id}");
        open.Click += (_, _) =>
        {
            NavigationService.Instance.OpenWebTab(
                new Uri($"http://127.0.0.1:{tunnel.LocalPort}"),
                tunnel.DisplayName,
                tunnel.Id);
            NavigationService.Instance.GoToPage("web");
        };
        actions.Children.Add(open);

        var edit = new Button { Content = "编辑" };
        AutomationProperties.SetAutomationId(edit, $"TunnelEdit_{tunnel.Id}");
        edit.Click += async (_, _) => await EditTunnelAsync(tunnel);
        actions.Children.Add(edit);

        var delete = new Button { Content = "删除" };
        AutomationProperties.SetAutomationId(delete, $"TunnelDelete_{tunnel.Id}");
        delete.Click += async (_, _) => await DeleteTunnelAsync(tunnel);
        actions.Children.Add(delete);

        grid.Children.Add(actions);
        card.Child = grid;
        return card;
    }

    private async Task EditTunnelAsync(TunnelConfig tunnel)
    {
        var dialog = new TunnelEditDialog(tunnel, tunnel.ServerId);
        if (await dialog.ShowAsync(XamlRoot) == ContentDialogResult.Primary && dialog.Result is not null)
        {
            await AppState.Instance.UpdateTunnelAsync(dialog.Result);
        }
    }

    private async Task DeleteTunnelAsync(TunnelConfig tunnel)
    {
        var dialog = new ContentDialog
        {
            Title = "删除隧道",
            Content = $"确定删除「{tunnel.DisplayName}」？",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await AppState.Instance.DeleteTunnelAsync(tunnel.Id);
        }
    }

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        var dialog = new TunnelEditDialog();
        if (await dialog.ShowAsync(XamlRoot) == ContentDialogResult.Primary && dialog.Result is not null)
        {
            await AppState.Instance.AddTunnelAsync(dialog.Result);
        }
    }

    private static Brush GetBrush(string key, Color fallback) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(fallback);
}
