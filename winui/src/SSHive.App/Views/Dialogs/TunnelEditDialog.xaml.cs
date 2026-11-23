using Microsoft.UI.Xaml.Controls;
using SSHive.App.Services;
using SSHive.Core.Models;

namespace SSHive.App.Views.Dialogs;

/// <summary>新增/编辑隧道。</summary>
public sealed partial class TunnelEditDialog : ContentDialog
{
    private readonly TunnelConfig? _original;

    public TunnelEditDialog(TunnelConfig? tunnel = null, string? serverId = null)
    {
        InitializeComponent();
        _original = tunnel;

        var servers = AppState.Instance.Servers;
        ServerCombo.ItemsSource = servers;
        ServerCombo.DisplayMemberPath = nameof(ServerConfig.DisplayName);
        if (servers.Count > 0)
        {
            var index = serverId is null ? 0 : servers.ToList().FindIndex(s => s.Id == serverId);
            ServerCombo.SelectedIndex = index < 0 ? 0 : index;
        }

        PrimaryButtonClick += OnPrimaryButtonClick;

        if (tunnel is null)
        {
            Title = "添加隧道";
            return;
        }

        Title = "编辑隧道";
        NameBox.Text = tunnel.Name;
        LocalPortBox.Value = tunnel.LocalPort;
        RemoteHostBox.Text = tunnel.RemoteHost;
        RemotePortBox.Value = tunnel.RemotePort;
        AutoStartCheck.IsChecked = tunnel.AutoStart;
        OpenOnStartCheck.IsChecked = tunnel.OpenOnStart;
        var tunnelServerIndex = servers.ToList().FindIndex(s => s.Id == tunnel.ServerId);
        if (tunnelServerIndex >= 0)
        {
            ServerCombo.SelectedIndex = tunnelServerIndex;
        }
    }

    public TunnelConfig? Result { get; private set; }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (ServerCombo.SelectedItem is not ServerConfig server)
        {
            args.Cancel = true;
            ErrorText.Text = "请先选择服务器";
            return;
        }

        var localPort = (int)(double.IsNaN(LocalPortBox.Value) ? 0 : LocalPortBox.Value);
        var remotePort = (int)(double.IsNaN(RemotePortBox.Value) ? 0 : RemotePortBox.Value);
        if (localPort <= 0 || localPort > 65535 || remotePort <= 0 || remotePort > 65535)
        {
            args.Cancel = true;
            ErrorText.Text = "端口必须在 1~65535 之间";
            return;
        }

        var remoteHost = RemoteHostBox.Text.Trim();
        if (string.IsNullOrEmpty(remoteHost))
        {
            args.Cancel = true;
            ErrorText.Text = "远端主机不能为空";
            return;
        }

        var tunnel = _original?.Copy() ?? new TunnelConfig();
        tunnel.ServerId = server.Id;
        tunnel.Name = NameBox.Text.Trim();
        tunnel.LocalPort = localPort;
        tunnel.RemoteHost = remoteHost;
        tunnel.RemotePort = remotePort;
        tunnel.AutoStart = AutoStartCheck.IsChecked == true;
        tunnel.OpenOnStart = OpenOnStartCheck.IsChecked == true;
        Result = tunnel;
    }
}
