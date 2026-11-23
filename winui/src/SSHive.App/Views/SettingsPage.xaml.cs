using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SSHive.App.Services;
using SSHive.Core.Logging;
using SSHive.Core.Update;

namespace SSHive.App.Views;

/// <summary>设置页：版本/更新、诊断模式、滚轮倍率、下载目录。</summary>
public sealed partial class SettingsPage : UserControl
{
    private UpdateInfo? _pendingUpdate;
    private bool _loading;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loading = true;
        var preferences = AppState.Instance.Preferences;
        VersionText.Text = $"当前版本 v{UpdateService.CurrentVersion()}";
        VerboseToggle.IsOn = LogBus.Instance.Verbose;
        WebScrollBox.Value = preferences.WebScrollMultiplier;
        TerminalScrollBox.Value = preferences.TerminalScrollMultiplier;
        ViewerScrollBox.Value = preferences.ViewerScrollFactor;
        DownloadDirBox.Text = preferences.DownloadDirectory ?? string.Empty;
        _loading = false;
    }

    private void OnVerboseToggled(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        LogBus.Instance.SetVerbose(VerboseToggle.IsOn);
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var preferences = AppState.Instance.Preferences;
        preferences.VerboseLogging = VerboseToggle.IsOn;
        preferences.WebScrollMultiplier = (int)Math.Clamp(WebScrollBox.Value, 1, 10);
        preferences.TerminalScrollMultiplier = (int)Math.Clamp(TerminalScrollBox.Value, 1, 10);
        preferences.ViewerScrollFactor = Math.Clamp(ViewerScrollBox.Value, 0.5, 8);
        preferences.DownloadDirectory = string.IsNullOrWhiteSpace(DownloadDirBox.Text)
            ? null
            : DownloadDirBox.Text.Trim();

        try
        {
            await AppState.Instance.SaveSettingsAsync();
            SaveText.Text = "已保存";
        }
        catch (Exception ex)
        {
            SaveText.Text = $"保存失败：{ex.Message}";
        }
    }

    private async void OnCheckUpdateClick(object sender, RoutedEventArgs e)
    {
        CheckButton.IsEnabled = false;
        UpdateText.Text = "正在检查…";
        try
        {
            var info = await UpdateService.CheckAsync();
            _pendingUpdate = info;

            switch (info.Status)
            {
                case UpdateStatus.Failed:
                    UpdateText.Text = $"检查失败：{info.Error}";
                    InstallButton.Visibility = Visibility.Collapsed;
                    break;
                case UpdateStatus.UpToDate:
                    UpdateText.Text = $"已是最新版本 v{info.CurrentVersion}";
                    InstallButton.Visibility = Visibility.Collapsed;
                    break;
                default:
                    var size = info.DownloadBytes is > 0
                        ? $"，安装包 {info.DownloadBytes / 1048576.0:0.0} MB"
                        : string.Empty;
                    UpdateText.Text = $"发现新版本 v{info.LatestVersion}{size}" +
                                      (string.IsNullOrWhiteSpace(info.Notes)
                                          ? string.Empty
                                          : "\n\n" + info.Notes);
                    InstallButton.Visibility = info.DownloadUrl is null
                        ? Visibility.Collapsed
                        : Visibility.Visible;
                    break;
            }
        }
        finally
        {
            CheckButton.IsEnabled = true;
        }
    }

    private async void OnInstallClick(object sender, RoutedEventArgs e)
    {
        var info = _pendingUpdate;
        if (info?.DownloadUrl is null)
        {
            return;
        }

        InstallButton.IsEnabled = false;
        CheckButton.IsEnabled = false;
        Progress.Visibility = Visibility.Visible;

        using var cts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<(long Received, long? Total)>(pair =>
            {
                if (pair.Total is > 0)
                {
                    Progress.Value = (double)pair.Received / pair.Total.Value;
                }

                UpdateText.Text = pair.Total is > 0
                    ? $"下载中 {pair.Received / 1048576.0:0.0} / {pair.Total.Value / 1048576.0:0.0} MB"
                    : $"下载中 {pair.Received / 1048576.0:0.0} MB";
            });

            var zip = await UpdateService.DownloadAsync(info, progress, cts.Token);
            UpdateText.Text = "正在解包…";
            var staged = await UpdateService.StageAsync(zip, info, cts.Token);

            var confirm = new ContentDialog
            {
                Title = $"更新已就绪：v{info.LatestVersion}",
                Content = "现在重启应用即可完成更新。\n\n" +
                          "助手会在应用退出后覆盖安装目录并重新启动，网页登录状态（WebView2 数据）会保留。",
                PrimaryButtonText = "立即重启并更新",
                CloseButtonText = "稍后",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot,
            };

            if (await confirm.ShowAsync() == ContentDialogResult.Primary)
            {
                UpdateService.Apply(staged, "sshive.exe", staged);
            }
        }
        catch (OperationCanceledException)
        {
            UpdateText.Text = "已取消";
        }
        catch (Exception ex)
        {
            UpdateText.Text = $"更新失败：{ex.Message}";
            LogBus.Instance.Error("Update", $"更新失败：{ex}");
        }
        finally
        {
            Progress.Visibility = Visibility.Collapsed;
            InstallButton.IsEnabled = true;
            CheckButton.IsEnabled = true;
        }
    }
}
