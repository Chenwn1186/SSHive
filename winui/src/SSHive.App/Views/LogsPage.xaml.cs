using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SSHive.App.Services;
using SSHive.Core.Logging;
using SSHive.Core.Storage;
using Windows.ApplicationModel.DataTransfer;

namespace SSHive.App.Views;

/// <summary>
/// 日志页：级别/标签过滤、诊断模式、复制/保存、跟随最新。
/// 行为与 Flutter 版 <c>_LogsTab</c> 一致。
/// </summary>
public sealed partial class LogsPage : UserControl
{
    private const string AllTags = "全部标签";

    private bool _subscribed;
    private IReadOnlyList<string> _knownTags = Array.Empty<string>();

    public LogsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            LogBus.Instance.Changed += OnLogChanged;
            _subscribed = true;
        }

        VerboseToggle.IsChecked = LogBus.Instance.Verbose;
        RebuildTagFilter(force: true);
        Render();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            LogBus.Instance.Changed -= OnLogChanged;
            _subscribed = false;
        }
    }

    private void OnLogChanged(object? sender, EventArgs e)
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
        RebuildTagFilter(force: false);
        Render();
    }

    private void RebuildTagFilter(bool force)
    {
        var tags = LogBus.Instance.Tags();
        if (!force && tags.SequenceEqual(_knownTags, StringComparer.Ordinal))
        {
            return;
        }

        _knownTags = tags;
        var selected = TagFilter.SelectedItem as string ?? AllTags;
        var items = new List<string> { AllTags };
        items.AddRange(tags);
        TagFilter.ItemsSource = items;
        TagFilter.SelectedItem = items.Contains(selected, StringComparer.Ordinal) ? selected : AllTags;
    }

    private void Render()
    {
        // 注意：XAML 里 LevelFilter 的 SelectedIndex 会在 InitializeComponent 期间触发
        // SelectionChanged，此时其它控件字段还没赋值——必须等加载完成后再渲染。
        if (!IsLoaded || LevelFilter is null || TagFilter is null || LogText is null)
        {
            return;
        }

        var bus = LogBus.Instance;
        var minLevel = SelectedMinLevel();
        var tag = SelectedTag();
        var entries = bus.Snapshot();

        var builder = new StringBuilder();
        var matched = 0;
        foreach (var entry in entries)
        {
            if (entry.Level < minLevel)
            {
                continue;
            }

            if (tag is not null && !string.Equals(entry.Tag, tag, StringComparison.Ordinal))
            {
                continue;
            }

            matched++;
            builder.AppendLine(entry.Format());
        }

        LogText.Text = builder.ToString();
        CountText.Text = $"{matched}/{entries.Count}" +
                         (bus.DroppedTrace > 0 ? $"（另有 {bus.DroppedTrace} 条 TRACE 未记录）" : string.Empty);

        if (FollowToggle.IsChecked == true)
        {
            DispatcherQueue.TryEnqueue(
                DispatcherQueuePriority.Low,
                () => LogScroll.ChangeView(null, LogScroll.ScrollableHeight, null, disableAnimation: true));
        }
    }

    private LogLevel SelectedMinLevel() => LevelFilter.SelectedIndex switch
    {
        0 => LogLevel.Trace,
        2 => LogLevel.Info,
        3 => LogLevel.Warn,
        4 => LogLevel.Error,
        _ => LogLevel.Debug,
    };

    private string? SelectedTag()
    {
        var tag = TagFilter.SelectedItem as string;
        return tag is null || string.Equals(tag, AllTags, StringComparison.Ordinal) ? null : tag;
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e) => Render();

    private async void OnVerboseToggle(object sender, RoutedEventArgs e)
    {
        var on = VerboseToggle.IsChecked == true;
        LogBus.Instance.SetVerbose(on);

        var state = AppState.Instance;
        state.Preferences.VerboseLogging = on;
        try
        {
            await state.SaveSettingsAsync();
        }
        catch (Exception ex)
        {
            LogBus.Instance.Warn("Log", $"保存诊断模式设置失败：{ex.Message}");
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        var text = LogBus.Instance.ExportText(SelectedMinLevel(), SelectedTag());
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        ShowNotice($"已复制 {text.Length} 字符日志（含环境头）", InfoBarSeverity.Success);
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDirectory);
            var file = Path.Combine(
                AppPaths.LogsDirectory,
                $"sshive-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            await File.WriteAllTextAsync(
                file,
                LogBus.Instance.ExportText(SelectedMinLevel(), SelectedTag()));
            ShowNotice($"已保存：{file}", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ShowNotice($"保存失败：{ex.Message}", InfoBarSeverity.Error);
        }
    }

    private void ShowNotice(string message, InfoBarSeverity severity)
    {
        Notice.Message = message;
        Notice.Severity = severity;
        Notice.IsOpen = true;
    }
}
