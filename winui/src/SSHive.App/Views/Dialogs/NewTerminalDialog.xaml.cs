using Microsoft.UI.Xaml.Controls;
using SSHive.App.Services;
using SSHive.Core.Models;

namespace SSHive.App.Views.Dialogs;

/// <summary>新建终端：只列出已连接的服务器。</summary>
public sealed partial class NewTerminalDialog : ContentDialog
{
    public NewTerminalDialog()
    {
        InitializeComponent();
        PrimaryButtonClick += OnPrimaryButtonClick;
        Opened += OnOpened;
    }

    public string? SelectedServerId { get; private set; }

    private void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        var state = AppState.Instance;
        var connected = state.Servers
            .Where(s => state.SessionOf(s.Id)?.IsConnected == true)
            .ToList();

        ServerList.ItemsSource = connected;
        ServerList.DisplayMemberPath = nameof(ServerConfig.DisplayName);
        if (connected.Count == 0)
        {
            HintText.Text = "没有已连接的服务器，请先在「服务器」页连接";
        }
        else
        {
            ServerList.SelectedIndex = 0;
        }
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (ServerList.SelectedItem is not ServerConfig server)
        {
            args.Cancel = true;
            HintText.Text = "请选择一台服务器";
            return;
        }

        SelectedServerId = server.Id;
    }
}
