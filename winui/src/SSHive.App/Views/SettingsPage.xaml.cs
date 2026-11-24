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
        Unloaded += (_, _) => UpdateNotifier.Changed -= OnUpdateChanged;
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

        UpdateNotifier.Changed -= OnUpdateChanged;
        UpdateNotifier.Changed += OnUpdateChanged;
        if (UpdateNotifier.Last is { } cached)
        {
            RenderResult(cached);
        }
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

    private CancellationTokenSource? _downloadCts;

    private async void OnCheckUpdateClick(object sender, RoutedEventArgs e)
    {
        CheckButton.IsEnabled = false;
        UpdateText.Text = "正在检查…";
        try
        {
            var info = await UpdateNotifier.CheckAsync(force: true);
            if (info is not null)
            {
                RenderResult(info);
            }
        }
        finally
        {
            CheckButton.IsEnabled = true;
        }
    }

    private void OnUpdateChanged(UpdateInfo info) =>
        DispatcherQueue.TryEnqueue(() => RenderResult(info));

    private void RenderResult(UpdateInfo info)
    {
        _pendingUpdate = info;
        var skipped = UpdateService.IsSkipped(info, AppState.Instance.Preferences.SkippedVersion);

        switch (info.Status)
        {
            case SSHive.Core.Update.UpdateStatus.Failed:
                UpdateText.Text = $"检查失败：{info.Error}";
                InstallButton.Visibility = Visibility.Collapsed;
                SkipButton.Visibility = Visibility.Collapsed;
                ReleaseLink.Visibility = Visibility.Collapsed;
                break;

            case SSHive.Core.Update.UpdateStatus.UpToDate:
                UpdateText.Text = $"已是最新版本 v{info.CurrentVersion}";
                InstallButton.Visibility = Visibility.Collapsed;
                SkipButton.Visibility = Visibility.Collapsed;
                ReleaseLink.Visibility = string.IsNullOrEmpty(info.ReleaseUrl)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                break;

            default:
                var size = info.DownloadBytes is > 0
                    ? $"，安装包 {info.DownloadBytes / 1048576.0:0.0} MB"
                    : string.Empty;
                var body = ReleaseNotes.ToPlainText(info.Notes);
                var notes = string.IsNullOrEmpty(body) ? string.Empty : Environment.NewLine + Environment.NewLine + body;
                UpdateText.Text = skipped
                    ? $"已忽略版本 v{info.LatestVersion}（当前 v{info.CurrentVersion}）{notes}"
                    : $"发现新版本 v{info.LatestVersion}{size}（当前 v{info.CurrentVersion}）{notes}";
                InstallButton.Visibility = skipped || info.DownloadUrl is null
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                SkipButton.Visibility = skipped ? Visibility.Collapsed : Visibility.Visible;
                ReleaseLink.Visibility = string.IsNullOrEmpty(info.ReleaseUrl)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                break;
        }
    }

    private void OnSkipVersionClick(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate?.LatestVersion is not { Length: > 0 } version)
        {
            return;
        }

        AppState.Instance.Preferences.SkippedVersion = version;
        _ = AppState.Instance.SaveSettingsAsync();
        RenderResult(_pendingUpdate);
    }

    private void OnCancelDownloadClick(object sender, RoutedEventArgs e)
    {
        _downloadCts?.Cancel();
    }

    private async void OnReleaseLinkClick(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate?.ReleaseUrl is { Length: > 0 } url)
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri(url));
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
        SkipButton.IsEnabled = false;
        CancelButton.Visibility = Visibility.Visible;
        Progress.Visibility = Visibility.Visible;
        Progress.Value = 0;

        using var cts = new CancellationTokenSource();
        _downloadCts = cts;
        try
        {
            var progress = new Progress<(long Received, long? Total)>(pair =>
            {
                if (pair.Total is > 0)
                {
                    Progress.Value = (double)pair.Received / pair.Total.Value;
                    UpdateText.Text = $"下载中 {pair.Received / 1048576.0:0.0} / {pair.Total.Value / 1048576.0:0.0} MB" +
                                      $"（{pair.Received * 100 / pair.Total.Value}%）";
                }
                else
                {
                    UpdateText.Text = $"下载中 {pair.Received / 1048576.0:0.0} MB";
                }
            });

            var zip = await UpdateService.DownloadAsync(info, progress, cts.Token);
            UpdateText.Text = "正在解包…";
            var staged = await UpdateService.StageAsync(zip, info, cts.Token);

            if (!UpdateService.CanWriteInstallDirectory(out var writeError))
            {
                await new ContentDialog
                {
                    Title = "无法自动更新",
                    Content = writeError + Environment.NewLine + Environment.NewLine + "请把应用放到用户可写目录，或以管理员身份运行后重试。",
                    CloseButtonText = "知道了",
                    XamlRoot = XamlRoot,
                }.ShowAsync();
                UpdateText.Text = "安装目录不可写，更新未应用";
                return;
            }

            var confirm = new ContentDialog
            {
                Title = $"更新已就绪：v{info.LatestVersion}",
                Content = "现在重启应用即可完成更新。" + Environment.NewLine + Environment.NewLine +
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
            UpdateText.Text = "已取消下载";
        }
        catch (Exception ex)
        {
            UpdateText.Text = $"更新失败：{ex.Message}";
            LogBus.Instance.Error("Update", $"更新失败：{ex}");
        }
        finally
        {
            _downloadCts = null;
            Progress.Visibility = Visibility.Collapsed;
            CancelButton.Visibility = Visibility.Collapsed;
            InstallButton.IsEnabled = true;
            CheckButton.IsEnabled = true;
            SkipButton.IsEnabled = true;
        }
    }
}
