using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SSHive.App.Services;
using SSHive.Core.Dsh;
using SSHive.Core.Logging;
using SSHive.Core.Models;

namespace SSHive.App.Views.Dialogs;

/// <summary>新建网页标签：手输地址 / 运行中的隧道 / 自动发现 dsh-web 最新地址。</summary>
public sealed partial class NewWebTabDialog : ContentDialog
{
    public NewWebTabDialog()
    {
        InitializeComponent();
        PrimaryButtonClick += OnPrimaryButtonClick;
        Opened += (_, _) =>
        {
            UrlBox.Focus(FocusState.Programmatic);
            UrlBox.SelectAll();
            BuildRunningTunnels();
        };
    }

    public Uri? Result { get; private set; }

    public string? TunnelId { get; private set; }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var text = UrlBox.Text.Trim();
        if (string.IsNullOrEmpty(text))
        {
            args.Cancel = true;
            HintText.Text = "请输入网址";
            return;
        }

        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "http://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
        {
            args.Cancel = true;
            HintText.Text = "网址无效";
            return;
        }

        Result = uri;
    }

    private void BuildRunningTunnels()
    {
        var state = AppState.Instance;
        var running = state.Tunnels
            .Where(t => state.RuntimeOf(t.Id)?.IsRunning == true)
            .ToList();

        TunnelPanel.Children.Clear();
        TunnelHeader.Visibility = running.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var tunnel in running)
        {
            var button = new Button
            {
                Content = $"{tunnel.DisplayName}　127.0.0.1:{tunnel.LocalPort}",
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            button.Click += (_, _) => UrlBox.Text = $"http://127.0.0.1:{tunnel.LocalPort}";
            TunnelPanel.Children.Add(button);
        }
    }

    private async void OnFetchClick(object sender, RoutedEventArgs e)
    {
        var state = AppState.Instance;
        var connected = state.Servers
            .Where(s => state.SessionOf(s.Id)?.IsConnected == true)
            .ToList();

        if (connected.Count == 0)
        {
            HintText.Text = "没有已连接的服务器，请先在「服务器」页连接";
            return;
        }

        FetchButton.IsEnabled = false;
        HintText.Text = "正在获取…";
        EndpointPanel.Children.Clear();

        try
        {
            var found = new List<DshEndpoint>();
            foreach (var server in connected)
            {
                var ssh = state.SessionOf(server.Id);
                if (ssh is null)
                {
                    continue;
                }

                var endpoint = await state.DiscoverDshAsync(ssh, server.DisplayName);
                if (endpoint is not null)
                {
                    state.MatchExistingTunnel(endpoint);
                    found.Add(endpoint);
                }
            }

            if (found.Count == 0)
            {
                HintText.Text = "未找到地址（dsh-web 未运行；或 journal 里启动时打印的 token 已被轮转——在服务器重启 dsh-web 后重试）";
                return;
            }

            HintText.Text = "选择一个地址打开：";
            foreach (var endpoint in found)
            {
                var button = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Content = endpoint.TunnelReady
                        ? $"{endpoint.ServerName}　就绪 · 127.0.0.1:{endpoint.LocalPort}" +
                          (endpoint.FromCache ? "（缓存）" : string.Empty)
                        : $"{endpoint.ServerName}　需转发端口 {endpoint.Port}（点击自动建立）" +
                          (endpoint.FromCache ? "（缓存）" : string.Empty),
                };
                button.Click += async (_, _) => await OpenEndpointAsync(endpoint, button);
                EndpointPanel.Children.Add(button);
            }
        }
        catch (Exception ex)
        {
            HintText.Text = $"获取失败：{ex.Message}";
            LogBus.Instance.Warn("DSH", $"获取地址失败：{ex.Message}");
        }
        finally
        {
            FetchButton.IsEnabled = true;
        }
    }

    private async Task OpenEndpointAsync(DshEndpoint endpoint, Button source)
    {
        source.IsEnabled = false;
        HintText.Text = "正在建立隧道…";
        try
        {
            var url = await AppState.Instance.EnsureDshLocalUrlAsync(endpoint);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                HintText.Text = "地址无效";
                return;
            }

            Result = uri;
            TunnelId = endpoint.TunnelId;
            Hide();
        }
        catch (Exception ex)
        {
            HintText.Text = $"建立隧道失败：{ex.Message}";
        }
        finally
        {
            source.IsEnabled = true;
        }
    }
}
