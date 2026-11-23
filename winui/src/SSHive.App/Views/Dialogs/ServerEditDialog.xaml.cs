using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SSHive.Core.Logging;
using SSHive.Core.Models;
using SSHive.Core.Ssh;

namespace SSHive.App.Views.Dialogs;

/// <summary>新增/编辑服务器。保存后由调用方写入 AppState（凭据落 secrets.dat）。</summary>
public sealed partial class ServerEditDialog : ContentDialog
{
    private readonly ServerConfig? _original;

    public ServerEditDialog(ServerConfig? server = null)
    {
        InitializeComponent();
        _original = server;

        if (server is null)
        {
            Title = "添加服务器";
            return;
        }

        Title = "编辑服务器";
        NameBox.Text = server.Name;
        HostBox.Text = server.Host;
        PortBox.Value = server.Port;
        UserBox.Text = server.Username;
        AuthCombo.SelectedIndex = server.UseKey ? 1 : 0;
        PasswordBox.Password = server.Password ?? string.Empty;
        KeyBox.Text = server.PrivateKey ?? string.Empty;
        PassphraseBox.Password = server.Passphrase ?? string.Empty;
        KeepaliveBox.Value = server.KeepaliveSeconds;
        SocksBox.Value = server.SocksPort;
        AutoConnectCheck.IsChecked = server.AutoConnect;
        AutoReconnectCheck.IsChecked = server.AutoReconnect;
        PrimaryButtonClick += OnPrimaryButtonClick;
    }

    /// <summary>保存成功后的服务器对象（仅当 Primary 结果时有效）。</summary>
    public ServerConfig? Result { get; private set; }

    private void OnAuthChanged(object sender, SelectionChangedEventArgs e)
    {
        if (KeyPanel is null || PasswordBox is null)
        {
            return;
        }

        var useKey = AuthCombo.SelectedIndex == 1;
        KeyPanel.Visibility = useKey ? Visibility.Visible : Visibility.Collapsed;
        PasswordBox.Visibility = useKey ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var host = HostBox.Text.Trim();
        var user = UserBox.Text.Trim();
        if (string.IsNullOrEmpty(host))
        {
            args.Cancel = true;
            TestResult.Text = "主机不能为空";
            return;
        }

        var useKey = AuthCombo.SelectedIndex == 1;
        if (useKey && string.IsNullOrWhiteSpace(KeyBox.Text))
        {
            args.Cancel = true;
            TestResult.Text = "请粘贴私钥内容，或改为密码认证";
            return;
        }

        var server = _original?.Copy() ?? new ServerConfig();
        server.Name = NameBox.Text.Trim();
        server.Host = host;
        server.Port = (int)(double.IsNaN(PortBox.Value) ? 22 : PortBox.Value);
        server.Username = user;
        server.AuthType = useKey ? "key" : "password";
        server.KeepaliveSeconds = (int)(double.IsNaN(KeepaliveBox.Value) ? 30 : KeepaliveBox.Value);
        server.SocksPort = (int)(double.IsNaN(SocksBox.Value) ? 0 : SocksBox.Value);
        server.AutoConnect = AutoConnectCheck.IsChecked == true;
        server.AutoReconnect = AutoReconnectCheck.IsChecked == true;
        server.Password = useKey ? null : PasswordBox.Password;
        server.PrivateKey = useKey ? KeyBox.Text.Trim() : null;
        server.Passphrase = useKey ? PassphraseBox.Password : null;

        Result = server;
    }

    private async void OnTestClick(object sender, RoutedEventArgs e)
    {
        var host = HostBox.Text.Trim();
        if (string.IsNullOrEmpty(host))
        {
            TestResult.Text = "先填写主机";
            return;
        }

        var probe = new ServerConfig
        {
            Host = host,
            Port = (int)(double.IsNaN(PortBox.Value) ? 22 : PortBox.Value),
            Username = UserBox.Text.Trim(),
            AuthType = AuthCombo.SelectedIndex == 1 ? "key" : "password",
            Password = PasswordBox.Password,
            PrivateKey = KeyBox.Text.Trim(),
            Passphrase = PassphraseBox.Password,
            KeepaliveSeconds = 0,
        };

        TestButton.IsEnabled = false;
        TestResult.Text = "正在连接…";
        try
        {
            var result = await SshSession.TestAsync(probe);
            TestResult.Text = result.Ok
                ? $"连接成功，主机指纹 {result.Fingerprint}"
                : $"连接失败：{result.Error}";
            LogBus.Instance.Info("SSH", result.Ok ? "测试连接成功" : $"测试连接失败：{result.Error}");
        }
        catch (Exception ex)
        {
            TestResult.Text = $"连接失败：{ex.Message}";
        }
        finally
        {
            TestButton.IsEnabled = true;
        }
    }
}
