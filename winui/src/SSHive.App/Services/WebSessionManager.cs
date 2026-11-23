using SSHive.Core.Logging;
using SSHive.Core.Storage;

namespace SSHive.App.Services;

/// <summary>
/// 网页标签管理：多开、切换、销毁、持久化（与 Flutter 版 WebSessionManager 一致）。
/// 页面只负责把 <see cref="WebSession"/> 渲染成 TabViewItem。
/// </summary>
public sealed class WebSessionManager
{
    public static WebSessionManager Instance { get; } = new();

    private readonly List<WebSession> _sessions = new();
    private System.Threading.Timer? _persistTimer;
    private bool _restored;

    public IReadOnlyList<WebSession> Sessions => _sessions;

    public int ActiveIndex { get; private set; } = -1;

    public bool IsEmpty => _sessions.Count == 0;

    public WebSession? Active =>
        ActiveIndex >= 0 && ActiveIndex < _sessions.Count ? _sessions[ActiveIndex] : null;

    public event EventHandler<WebSession>? SessionOpened;

    public event EventHandler<WebSession>? SessionClosed;

    public event EventHandler? Changed;

    public WebSession Open(Uri url, string? title = null, string? tunnelId = null)
    {
        var session = new WebSession(url, title, tunnelId);
        session.Changed += OnSessionChanged;
        _sessions.Add(session);
        ActiveIndex = _sessions.Count - 1;

        LogBus.Instance.Info("Web", $"打开标签 {url}" + (title is null ? string.Empty : $"（{title}）"));
        SessionOpened?.Invoke(this, session);
        RaiseChanged();
        Persist();
        return session;
    }

    public void Activate(int index)
    {
        if (index < 0 || index >= _sessions.Count || index == ActiveIndex)
        {
            return;
        }

        ActiveIndex = index;
        RaiseChanged();
        Persist();
    }

    public void Close(int index)
    {
        if (index < 0 || index >= _sessions.Count)
        {
            return;
        }

        var session = _sessions[index];
        _sessions.RemoveAt(index);
        session.Changed -= OnSessionChanged;
        session.Dispose();

        if (ActiveIndex >= _sessions.Count)
        {
            ActiveIndex = _sessions.Count - 1;
        }

        LogBus.Instance.Info("Web", $"销毁标签 {session.Url}");
        SessionClosed?.Invoke(this, session);
        RaiseChanged();
        Persist();
    }

    public void CloseAll()
    {
        foreach (var session in _sessions.ToList())
        {
            session.Changed -= OnSessionChanged;
            session.Dispose();
            SessionClosed?.Invoke(this, session);
        }

        _sessions.Clear();
        ActiveIndex = -1;
        RaiseChanged();
        Persist();
        LogBus.Instance.Info("Web", "已关闭全部网页标签");
    }

    /// <summary>清除所有站点 Cookie（所有 WebView 共享存储）。</summary>
    public void ClearCookies()
    {
        var view = _sessions.FirstOrDefault(s => s.View?.CoreWebView2 is not null)?.View;
        if (view?.CoreWebView2 is { } core)
        {
            core.CookieManager.DeleteAllCookies();
            LogBus.Instance.Info("Web", "已清除全部 Cookie");
        }
    }

    /// <summary>启动时还原上次打开的标签（页面重新加载，Cookie 保留登录态）。</summary>
    public void Restore()
    {
        if (_restored)
        {
            return;
        }

        _restored = true;
        var state = AppState.Instance.Preferences.WebSessions;
        if (state?.Sessions is not { Count: > 0 } saved)
        {
            return;
        }

        foreach (var item in saved)
        {
            if (!Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
            {
                continue;
            }

            Open(uri, item.Title, item.TunnelId);
        }

        if (state.ActiveIndex >= 0 && state.ActiveIndex < _sessions.Count)
        {
            ActiveIndex = state.ActiveIndex;
        }

        RaiseChanged();
        LogBus.Instance.Info("Web", $"已还原 {_sessions.Count} 个网页标签");
    }

    /// <summary>把当前标签写入设置（500ms 去抖，避免切标签时频繁写盘）。</summary>
    public void Persist()
    {
        _persistTimer?.Dispose();
        _persistTimer = new System.Threading.Timer(
            _ => SaveNow(),
            null,
            TimeSpan.FromMilliseconds(500),
            Timeout.InfiniteTimeSpan);
    }

    private void SaveNow()
    {
        try
        {
            var state = new WebSessionsState
            {
                ActiveIndex = ActiveIndex,
                Sessions = _sessions.Select(s => new WebSessionState
                {
                    Url = s.Url.ToString(),
                    Title = s.Title,
                    TunnelId = s.TunnelId,
                }).ToList(),
            };
            AppState.Instance.Preferences.WebSessions = state;
            _ = AppState.Instance.SaveSettingsAsync();
        }
        catch (Exception ex)
        {
            LogBus.Instance.Warn("Web", $"保存标签状态失败：{ex.Message}");
        }
    }

    private void OnSessionChanged(object? sender, EventArgs e) => RaiseChanged();

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
