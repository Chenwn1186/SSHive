using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using SSHive.Core.Logging;
using SSHive.Core.Models;

namespace SSHive.App.Services;

/// <summary>
/// 一个网页标签（与 Flutter 版 <c>WebSession</c> 语义一致）：
/// 页面常驻，切标签不销毁；Cookie 由共享的 WebView2 数据目录持久化。
/// </summary>
public sealed class WebSession : IDisposable
{
    private WebView2? _view;
    private bool _attached;

    public WebSession(Uri url, string? title, string? tunnelId)
    {
        Url = url;
        Title = title;
        TunnelId = tunnelId;
    }

    public Uri Url { get; private set; }

    public string? Title { get; set; }

    public string? TunnelId { get; }

    public bool Loading { get; set; } = true;

    public string? Error { get; set; }

    public WebView2? View => _view;

    public string DisplayTitle =>
        string.IsNullOrWhiteSpace(Title) ? Url.ToString() : Title!;

    public event EventHandler? Changed;

    /// <summary>创建（或取回）WebView2 控件；调用方负责把它放进可视树。</summary>
    public WebView2 EnsureView() => _view ??= new WebView2();

    public async Task InitializeAsync(CoreWebView2Environment environment, Uri target)
    {
        if (_attached)
        {
            await NavigateAsync(target);
            return;
        }

        _attached = true;
        Url = target;

        var view = EnsureView();
        await view.EnsureCoreWebView2Async(environment);

        var core = view.CoreWebView2;
        core.Settings.AreDevToolsEnabled = true;
        core.Settings.IsStatusBarEnabled = false;
        core.NavigationStarting += (_, _) =>
        {
            Loading = true;
            Error = null;
            Changed?.Invoke(this, EventArgs.Empty);
        };
        core.NavigationCompleted += (_, args) =>
        {
            Loading = false;
            if (!args.IsSuccess)
            {
                Error = $"加载失败：{args.WebErrorStatus}";
                LogBus.Instance.Error("Web", $"{Url}: {args.WebErrorStatus}");
            }

            Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? Title : core.DocumentTitle;
            Changed?.Invoke(this, EventArgs.Empty);
        };
        core.DocumentTitleChanged += (_, _) =>
        {
            Title = core.DocumentTitle;
            Changed?.Invoke(this, EventArgs.Empty);
        };
        core.NewWindowRequested += async (_, args) =>
        {
            // 站内开新窗口：交给系统浏览器，避免弹出无宿主窗口
            args.Handled = true;
            if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri))
            {
                await Windows.System.Launcher.LaunchUriAsync(uri);
            }
        };

        core.Navigate(target.ToString());
        LogBus.Instance.Info("Web", $"WebView 已创建：{target}");
    }

    public async Task NavigateAsync(Uri target)
    {
        Url = target;
        if (_view?.CoreWebView2 is { } core)
        {
            core.Navigate(target.ToString());
            LogBus.Instance.Debug("Web", $"导航：{target}");
        }
    }

    /// <summary>刷新：dsh 标签先换新 token 再按新地址加载（旧 token 会 401）。</summary>
    public async Task ReloadAsync()
    {
        var core = _view?.CoreWebView2;
        if (core is null)
        {
            return;
        }

        var target = await WebTokenRefresher.RefreshAsync(this);
        if (target is not null && target.ToString() != core.Source)
        {
            core.Navigate(target.ToString());
        }
        else
        {
            core.Reload();
        }
    }

    public Uri? CurrentUrl =>
        _view?.CoreWebView2?.Source is { Length: > 0 } source &&
        Uri.TryCreate(source, UriKind.Absolute, out var uri)
            ? uri
            : null;

    public void Dispose()
    {
        var view = _view;
        _view = null;
        if (view is not null)
        {
            try
            {
                view.Close();
            }
            catch
            {
                // 忽略
            }
        }
    }
}
